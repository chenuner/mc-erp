# 邊緣存儲接入手冊：fnOS NAS + WireGuard
> 可能不会實施

> 狀態：方案草案，尚未實施（2026-11-29）。
> 目標：ERP 的圖片／文件本體從雲伺服器本地卷搬到辦公室的 fnOS NAS，兩端用 WireGuard 組虛擬內網。
> 相關文檔：[storage.md](../specs/domain/storage.md)、[deploy/README.md](../deploy/README.md)、[tech-stack.md](../specs/tech-stack.md)。

---

## 0. 結論（先看這段）

| 項目 | 決定 |
|---|---|
| 拓撲 | 雲伺服器（VPS）當 WireGuard 樞紐，fnOS NAS 主動撥號進來；**辦公室路由器不用做端口映射** |
| 地址 | WG 網段 `10.66.0.0/24`：VPS `10.66.0.1`，NAS `10.66.0.2` |
| 存儲協議 | **SMB 3.1.1（CIFS）**，NAS 已開 445；不用 WebDAV（未啟用），暫不用 S3（要加依賴） |
| 接入方式 | VPS 把 NAS 共享掛到 `/mnt/fnos-erp`，容器用 bind mount 取代 named volume `storage` |
| 代碼改動 | **後端零改動**（`IFileStorage` 不動）；只改 `docker-compose.prod.yml`、`deploy/deploy.sh` 和伺服器掛載 |
| 關鍵防呆 | 掛載哨兵檔 `.storage-ok` + 容器健康檢查；掛載丟失時容器「不健康」，部署會失敗，而不是默默把圖寫到本機盤 |
| 主要代價 | NAS 或辦公室斷網時，**圖片讀寫不可用**（登入、考勤、會計等非圖片功能不受影響）；所有圖片讀取要多走一趟 VPS↔辦公室 |

---

## 1. 我在 NAS 上實測到的事實

`http://192.168.0.105:5666/` 是 **飛牛 fnOS** 的 Web 控制台（nginx）。從這台開發機掃描的結果：

| 端口 | 狀態 | 用途 |
|---|---|---|
| 5666 | 開 | fnOS Web UI |
| 80 / 443 | 開 | 可能是 Web UI 的 HTTP/HTTPS 入口 |
| 445 / 139 | 開 | SMB 檔案共享（**本次要用**） |
| 2049 | 開 | NFS（備選） |
| 5005 / 5006 | 關 | WebDAV 未啟用 |
| 9000 / 9001 | 關 | 沒有 MinIO / S3 |
| 22 | 關 | SSH 未開啟（裝 WireGuard 前要在 fnOS 設定裡打開，用完可關） |

> 這些是從辦公室內網看到的；對公網的暴露情況需要在路由器/防火牆上再確認一次。

---

## 2. 代碼側現狀（決定改動範圍）

- 所有文件內容都走 `IFileStorage`（`backend/Features/Storage/Services/IFileStorage.cs`），目前唯一實現是 `LocalFileStorage`：寫到 `Storage:RootPath`，檔名 `{Guid}{擴展名}`，邊寫邊算 MD5。
- 生產 `docker-compose.prod.yml` 用 named volume `storage` 掛到 `/app/storage-files`；容器以 `USER app` 執行（.NET 8+ 鏡像的 `app` 用戶 **UID/GID 1654**，上線前用 `docker run --rm --entrypoint id mc-erp-backend:latest` 再確認一次）。
- 上傳上限：通用 20 MB；票據/考勤卡 4 MB。全部經過同一個 `SaveAsync`。
- 前端按 `id` 取圖、按 `MD5` 做瀏覽器快取；後端下載是 `Results.File(stream, ...)`，直接流式轉發。
- 部署由 GitHub Actions 把 release 包解到 `/opt/mc-erp/app`，**會覆蓋 compose 檔**。所以任何 compose 改動必須進 repo，不能只改伺服器。

結論：把「本地目錄」換成「NAS 掛載目錄」在應用層是透明的，`LocalFileStorage` 一行都不用改。

---

## 3. 三種方案，為什麼選 A

| 方案 | 做法 | 優點 | 缺點 |
|---|---|---|---|
| **A. SMB 掛載（推薦）** | NAS 共享 → `/mnt/fnos-erp` → 容器 bind mount | 零代碼改動；NAS 做 RAID/快照；VPS 磁盤立刻釋放 | 依賴隧道；SMB 斷線要處理；每次讀取多一跳 |
| B. 本地為主 + 同步到 NAS | 照舊存本地卷，rclone/rsync 定時推到 NAS | ERP 不依賴 NAS，最穩 | 不釋放 VPS 磁盤；NAS 只是備份，不是「存這裡」；刪除/去重語義要另外處理 |
| C. NAS 上跑 MinIO + S3 Provider | 新增 `S3StorageProvider` + AWS SDK | 協議更耐斷線、可重試、天然內容尋址 | 要加依賴（tech-stack 未列）、多一個服務要維護、NAS 掛了結果一樣 |

**選 A**：最符合「把圖片存到這個網盤」的目標，改動最小，出問題可以一鍵切回本地卷。C 留作容量/併發上來後的演進選項（見 §9）。

---

## 4. 網絡設計

### 4.1 拓撲

```
        公網 UDP 51820
┌──────────────────────┐        ┌─────────────────────────────┐
│ 雲伺服器 VPS (香港)   │◄──────►│ fnOS NAS  10.66.0.2          │
│ nginx / ERP / PG      │  wg0   │ 辦公室內網 192.168.0.105     │
│ wg0: 10.66.0.1        │        │ 主動撥號，PersistentKeepalive │
│ /mnt/fnos-erp (CIFS)  │        │ SMB 共享 erp-storage          │
└──────────────────────┘        └─────────────────────────────┘
        ▲                                      ▲
        │ 443/80                               │ 445（僅 LAN 與 WG）
   員工瀏覽器                             辦公室電腦
```

- 只有 VPS 需要公網入口：**UDP 51820**（雲安全組 + ufw）。
- NAS 在 NAT 後面，靠 `PersistentKeepalive = 25` 維持映射；辦公室公網 IP 變了也不影響。
- VPS 的 `AllowedIPs` 只給 `10.66.0.2/32`，**不開 IP 轉發、不讓 VPS 進辦公室內網**（最小權限）。
- 兩端都不是「全流量走 VPN」，只路由 `10.66.0.0/24`，不影響原有上網。

### 4.2 WireGuard 設定

VPS（`/etc/wireguard/wg0.conf`）：

```ini
[Interface]
Address = 10.66.0.1/24
ListenPort = 51820
PrivateKey = <VPS_PRIVATE_KEY>

[Peer]
# fnOS NAS（辦公室）
PublicKey = <NAS_PUBLIC_KEY>
AllowedIPs = 10.66.0.2/32
```

NAS（`/etc/wireguard/wg0.conf`）：

```ini
[Interface]
Address = 10.66.0.2/24
PrivateKey = <NAS_PRIVATE_KEY>

[Peer]
PublicKey = <VPS_PUBLIC_KEY>
Endpoint = <VPS_PUBLIC_IP>:51820
AllowedIPs = 10.66.0.1/32
PersistentKeepalive = 25
```

生成密鑰（兩端各自執行，私鑰不要外傳）：

```bash
sudo install -d -m 700 /etc/wireguard
sudo sh -c 'umask 077; wg genkey > /etc/wireguard/wg.key; wg pubkey < /etc/wireguard/wg.key > /etc/wireguard/wg.pub'
sudo cat /etc/wireguard/wg.key   # 填進 wg0.conf 的 PrivateKey
sudo cat /etc/wireguard/wg.pub   # 填到對端的 PublicKey
```

啟動與開機自啟：

```bash
sudo systemctl enable --now wg-quick@wg0
sudo wg show
```

### 4.3 驗證

```bash
# VPS → NAS
ping -c 3 10.66.0.2
# MTU（1420 正常；若不通再往下調 1380 / 1350）
ping -M do -s 1392 -c 1 10.66.0.2
# 吞吐（可選，兩端都裝 iperf3）
iperf3 -c 10.66.0.2 -t 10
```

`wg show` 的 `latest handshake` 應該在 2 分鐘內；`transfer` 有雙向位元組。

### 4.4 如果 UDP 51820 被擋

少數雲廠商/公司防火牆只放行 TCP。備選順序：

1. 換 `ListenPort = 443`（UDP/443 通常被放行）；
2. 仍不行再考慮 `udp2raw` / `wstunnel`（複雜度上升，不建議第一版就上）；
3. 實在不行的話，退到方案 B（本地為主 + 同步）。

---

## 5. fnOS 側步驟

### 5.1 存儲池與共享目錄

1. 確認存儲池是 **RAID1/RAID5**（單盤沒有冗餘），文件系統建議 Btrfs（快照需要）。
2. 建共享文件夾 `erp-storage`，例如 `/vol1/erp-storage`。
3. 在共享裡再建子目錄 `mc-erp`（ERP 專用），不要在共享根目錄混放其他東西。
4. 若共享有「回收站」選項，**關掉**：ERP 是軟刪除 + 按 MD5 去重的，回收站會讓已刪文件繼續佔空間，也讓「刪了 A、B 的圖也不見」的邏輯變難排查。

### 5.2 專用帳號

- 新建本地用戶 `erpstore`（不要用管理員帳號），只授予 `erp-storage` 的讀寫權限。
- 密碼用密碼管理器生成，長度 ≥ 24；只填在 VPS 的憑證檔裡。
- 若有多台伺服器要用，再建不同帳號，方便單獨停用。

### 5.3 SMB 設定

- 啟用 SMB 服務，**最低協議 SMB2，建議只開 SMB3**；關閉 SMB1，禁用 guest/匿名。
- 共享只給 `erpstore` 讀寫，其他帳號不要給權限。
- 確認共享名就是 `erp-storage`（掛載路徑 `//10.66.0.2/erp-storage`）。

### 5.4 在 NAS 上裝 WireGuard

fnOS 基於 Debian，最省事是原生安裝（比 Docker 版少一層網絡命名空間的坑）：

```bash
sudo apt update && sudo apt install -y wireguard
# 按 §4.2 寫 /etc/wireguard/wg0.conf
sudo chmod 600 /etc/wireguard/wg0.conf
sudo systemctl enable --now wg-quick@wg0
```

- 需要先在 fnOS 設定裡打開 SSH（預設 22），裝完可以再關。
- fnOS 系統大版本升級後，**回來確認 `wg-quick@wg0` 還在、`apt` 裝的包沒被清掉**（寫進升級檢查清單）。
- 如果實在不給 SSH，再用 Docker 方案：`linuxserver/wireguard`，`network_mode: host` + `cap_add: NET_ADMIN`，配置放 `/config/wg_confs/wg0.conf`；效果一樣，但排錯更繞。

### 5.5 防火牆

- 若 fnOS/上層有防火牆：只允許 `10.66.0.1`（和辦公室 LAN）訪問 **445**，其餘來源拒絕。
- 不要把 445、5666 映射到公網。
- 辦公室出口防火牆只需放行 **到 VPS 公網 IP 的 UDP 51820 出站**。

### 5.6 可靠性細節

- **硬盤休眠**：如果開了休眠，第一次讀圖可能卡 5–10 秒。ERP 圖片是低頻隨機讀，建議對這個池關閉休眠，或接受首次延遲。
- **UPS**：NAS 停電 = ERP 圖片不可用，建議接 UPS 並設置斷電自動關機。
- **快照**：對 `erp-storage` 開每日快照，保留 30 天（Btrfs）。快照**不是備份**，見 §10.3。
- **SMART/告警**：開啟 fnOS 的硬盤健康通知（郵件/App），至少每週看一眼。

---

## 6. VPS 側步驟

### 6.1 安裝

```bash
sudo apt update && sudo apt install -y wireguard cifs-utils
```

按 §4.2 配好 `wg0`，並在雲安全組放行 **UDP 51820**（若開了 ufw：`sudo ufw allow 51820/udp`）。

### 6.2 SMB 憑證

```bash
sudo install -m 600 /dev/null /etc/fnos-erp.cred
sudo tee /etc/fnos-erp.cred >/dev/null <<'EOF'
username=erpstore
password=貼上密碼
domain=WORKGROUP
EOF
sudo chmod 600 /etc/fnos-erp.cred
```

### 6.3 掛載（fstab）

```fstab
//10.66.0.2/erp-storage  /mnt/fnos-erp  cifs  credentials=/etc/fnos-erp.cred,uid=1654,gid=1654,file_mode=0640,dir_mode=0750,iocharset=utf8,vers=3.1.1,soft,echo_interval=30,nofail,_netdev,x-systemd.automount,x-systemd.idle-timeout=0  0  0
```

要點：

- `uid/gid=1654`：容器內 `app` 用戶；上線前用 `docker run --rm --entrypoint id mc-erp-backend:latest` 核對。
- `nofail` + `x-systemd.automount`：NAS 沒起來時伺服器仍能開機（DB、官網不受影響），第一次訪問 `/mnt/fnos-erp` 時再掛。
- `x-systemd.idle-timeout=0`：不要因為閒置自动卸載，避免容器還開著、掛載卻被收走。
- `soft`：I/O 卡住時會返回錯誤而不是無限阻塞。代價是極端情況下可能寫出半個文件；ERP 上傳是「失敗就報錯、用戶重試」，可以接受。要更強一致性可改 `hard`，但必須接受進程可能卡住。
- `vers=3.1.1`：SMB3；fnOS 若不支持再降 `3.0` / `2.1`。

生效與驗證：

```bash
sudo systemctl daemon-reload
sudo mount /mnt/fnos-erp
findmnt -no SOURCE,FSTYPE,OPTIONS /mnt/fnos-erp
df -h /mnt/fnos-erp          # 應該看到 NAS 的容量，而不是 VPS 根盤
```

### 6.4 讀寫與帶寬實測

```bash
# 寫 64MB（用容器同一個 uid）
sudo -u '#1654' dd if=/dev/zero of=/mnt/fnos-erp/mc-erp/.speedtest bs=1M count=64 conv=fsync
sudo -u '#1654' dd if=/mnt/fnos-erp/mc-erp/.speedtest of=/dev/null bs=1M
sudo rm -f /mnt/fnos-erp/mc-erp/.speedtest

# 隨機小文件（模擬圖片）延遲
time sudo -u '#1654' cp /etc/hostname /mnt/fnos-erp/mc-erp/.t && sudo rm -f /mnt/fnos-erp/mc-erp/.t
```

驗收參考：順序寫入 ≥ 30 MB/s、單檔 4 MB 上傳 < 1.5 秒（不含瀏覽器到 VPS 的那段）。做不到就說明辦公室上行或隧道有瓶頸，先解決再切換。

### 6.5 哨兵檔

在 NAS 共享裡放一個標記檔，用來判斷「掛載真的在」：

```bash
sudo -u '#1654' touch /mnt/fnos-erp/mc-erp/.storage-ok
```

容器健康檢查會 `test -f /app/storage-files/.storage-ok`。**掛載丟失時哨兵看不到 → 容器不健康**，這是防止「默默寫到本機盤」的關鍵。

---

## 7. ERP 接入改動（repo 側）

> 必須改 repo：CI 每次部署都會用 release 包覆蓋 `/opt/mc-erp/app/docker-compose.prod.yml`，手改伺服器只會在下一次部署被還原。

### 7.1 `docker-compose.prod.yml`

```diff
   backend:
     volumes:
-      - storage:/app/storage-files
+      - /mnt/fnos-erp/mc-erp:/app/storage-files
       - logs:/app/logs
     healthcheck:
-      test: ["CMD", "curl", "--fail", "--silent", "--show-error", "--max-time", "8", "http://127.0.0.1:8080/health"]
+      # 先確認 NAS 掛載還在（哨兵檔），再探活；避免掛載丟失時把圖寫到本機盤
+      test: ["CMD-SHELL", "test -f /app/storage-files/.storage-ok && curl --fail --silent --show-error --max-time 8 http://127.0.0.1:8080/health"]
       interval: 10s
       timeout: 10s
```

`volumes:` 裡的 `storage:` 先保留不刪（不影響運行，方便回滾）；確認穩定 30 天後再刪。

### 7.2 `deploy/deploy.sh` 預檢

放在 `compose config` 之後、`docker load` **之前**（這樣檢查失敗時舊版本還在跑，不會造成停機）：

```bash
# NAS 存儲：掛載不在就別開始部署，否則容器會把圖寫到本機盤
findmnt -n -o SOURCE /mnt/fnos-erp | grep -qx '//10.66.0.2/erp-storage' \
  || { log "storage mount missing or wrong: /mnt/fnos-erp" >&2; exit 1; }
```

容器內的哨兵檢查由 compose healthcheck 兜底：`up --wait` 會因為 backend unhealthy 而失敗。

### 7.3 為什麼不能只靠 bind mount

Docker 在 bind mount 源目錄不存在時會**自動建空目錄**（這裡是 `/mnt/fnos-erp/mc-erp`）。NAS 沒掛上時：

1. 容器照樣啟動；
2. 上傳「成功」寫進 VPS 根盤；
3. 掛載恢復後，這些文件被掛載點遮住，等於丟失。

所以三層防護缺一不可：**deploy 預檢（findmnt）+ 健康檢查（哨兵）+ 監控（§10）**。

### 7.4 可選：把存儲納入 `/health`

現在 `/health` 只查 PostgreSQL。若想讓負載均衡/監控也能看到存儲狀態，可在 `Program.cs` 的 health checks 加一個只檢查哨兵檔的 `storage` 檢查（不寫盤、不訪問 NAS，成本≈0）。第一版可以不加，compose healthcheck 已經覆蓋。

---

## 8. 存量數據遷移（維護窗口約 30–60 分鐘）

### 8.1 盤點

```bash
cd /opt/mc-erp/app
sudo docker compose --env-file ../.env -f docker-compose.prod.yml ps

# 舊卷裡有多少檔案、多大
sudo docker run --rm -v mc-erp-production_storage:/v alpine sh -c \
  'echo files=$(find /v -type f | wc -l); du -sh /v'

# 資料庫裡有多少有效記錄（有 MD5 的才有去重）
sudo docker compose --env-file ../.env -f docker-compose.prod.yml exec -T postgres \
  psql -U mc_erp -d mc_erp -Atc \
  'select count(*) filter (where "Md5" is not null), count(*) from storage_files where "IsDeleted" = false'
```

> 卷名以 `docker volume ls` 為準（compose 專案名是 `mc-erp-production`）。

### 8.2 第一次預拷（不停機）

```bash
ls /mnt/fnos-erp/mc-erp >/dev/null          # 觸發 automount
sudo tar -C /var/lib/docker/volumes/mc-erp-production_storage/_data -cf - . \
  | sudo tar -C /mnt/fnos-erp/mc-erp -xf -
```

### 8.3 停寫 + 增量

```bash
sudo docker compose --env-file ../.env -f docker-compose.prod.yml stop backend
# 再跑一次 8.2 的 tar 管道（覆蓋式增量，檔案數不多時最簡單）
```

### 8.4 校驗

```bash
# 檔案數對得上
find /mnt/fnos-erp/mc-erp -type f | wc -l

# 資料庫每一筆都要能在 NAS 找到
sudo docker compose --env-file ../.env -f docker-compose.prod.yml exec -T postgres \
  psql -U mc_erp -d mc_erp -Atc \
  'select "StoredName" from storage_files where "IsDeleted" = false' > /tmp/names.txt
while IFS= read -r n; do
  [[ -z $n ]] && continue
  [[ -f /mnt/fnos-erp/mc-erp/$n ]] || echo "MISSING $n"
done < /tmp/names.txt
```

輸出必須為空。再抽 3–5 個檔案比對 `md5sum` 與資料庫 `Md5`。

### 8.5 切換

```bash
# 用新 compose（含 §7.1 改動）啟動
sudo docker compose --env-file ../.env -f docker-compose.prod.yml up -d --wait
sudo docker compose --env-file ../.env -f docker-compose.prod.yml ps
```

打開 ERP：上傳一張票據原圖 → 在 fnOS 文件管理器確認 `mc-erp` 裡多了一個 `*.jpg`；再下載/預覽同一張圖。

### 8.6 回滾

- 把 compose 的 bind mount 改回 `storage:/app/storage-files`，`up -d` 即回舊數據（舊卷一直沒動）。
- 舊卷保留 **30 天**再考慮刪除；期間 NAS 上新增的檔案如需回滾，單獨用 tar 反向複製。

---

## 9. 容量、性能與演進

### 9.1 容量

- 票據/考勤卡上限 4 MB，通用文件 20 MB；按 2,000 張/年 × 3 MB ≈ **6 GB/年**，1 TB 可用很多年。
- 但 MD5 去重後「邏輯記錄」可能遠多於物理文件，容量按物理文件算。
- NAS 快照會佔額外空間（每日增量），容量規劃留 30%。

### 9.2 性能

- 每個圖片請求變成：瀏覽器 → VPS（nginx/後端）→ WG → NAS → 再回傳。**VPS 的上下行都要承擔一次圖片流量**。
- 4 MB 圖片在 5–10 ms RTT、50 Mbps 隧道下約 0.7–1 秒；20 MB 通用文件可能 4–6 秒。上傳同理。
- 若員工大多在辦公室，這等於「辦公室 → 雲 → 辦公室」繞一圈。可考慮的優化（都不是第一版必須）：
  1. **縮略圖**：列表頁只加載縮略圖（新端點 + 生成緩存），這是收益最大的一步；
  2. **nginx 緩存**：對 `/api/storage/files/{id}/download` 做 `proxy_cache`。注意：這些接口靠 JWT 授權，nginx 緩存會繞過權限檢查，**不能直接開**；要做的話得用 `auth_request` 先向後端鑒權，複雜度高；
  3. **容器內本地讀緩存**：`CachingFileStorage` 裝飾器 + 容量上限，屬於代碼改動，留到有實際壓力再說。

### 9.3 目錄結構

目前是**扁平目錄 + GUID 檔名**，幾萬個文件對 ext4/Btrfs 沒問題，ERP 也從不列目錄。但 fnOS 的文件管理器/相冊裡看到的是 `3f2a...jpg`，不適合人工翻閱。若要在 NAS 上可視化瀏覽，屬於另一個需求（按年月/類別導出帶人名的副本，或改用 `yyyy/MM/<md5>.jpg` 佈局），不要和本次切換混在一起做。

---

## 10. 可靠性與監控

### 10.1 故障矩陣

| 故障 | ERP 表現 | 檢測 | 恢復 |
|---|---|---|---|
| NAS 關機 / 停電 | 圖片上傳、預覽 500；其他功能正常 | 健康檢查失敗、`/health` 仍綠（只查 DB） | NAS 開機後 automount 重掛；必要時 `sudo mount /mnt/fnos-erp` |
| 辦公室斷網 / 公網 IP 變 | 同上 | `wg show` handshake 超過 3 分鐘 | 網絡恢復後 keepalive 自動重連 |
| WG 進程掛掉 | 同上 | `wg show` 無 handshake | `systemctl restart wg-quick@wg0` |
| SMB 憑證錯/改密 | 掛載失敗（EACCES） | `dmesg`、`mount` 報錯 | 更新 `/etc/fnos-erp.cred` 後重掛 |
| NAS 空間滿 | 上傳失敗，讀取正常 | `df -h /mnt/fnos-erp` | 清理/擴容/快照策略 |
| 掛載丟失但容器在跑 | 讀寫報 I/O 錯誤（不會寫本機） | 健康檢查失敗 | 重掛；必要時重啟 backend |
| VPS 磁盤滿 | 日誌/鏡像寫不進，與 NAS 無關 | 部署腳本已有 2 GiB 預檢 | 既有清理流程 |

### 10.2 監控項（建議加一個每分鐘的 timer）

```bash
# 1) 隧道
wg show wg0 latest-handshakes        # 超過 180 秒沒握手 → 告警
# 2) 掛載
findmnt -n -o SOURCE /mnt/fnos-erp   # 必須是 //10.66.0.2/erp-storage
# 3) 容量
df -h /mnt/fnos-erp                  # > 80% 告警
# 4) 容器
docker inspect --format '{{.State.Health.Status}}' $(docker ps -qf name=backend)
```

告警通道沿用公司現有的（郵件/Telegram/飛書皆可）；沒有的話至少寫 `logger` + 每日檢查。**沒有告警的監控等於沒有監控。**

### 10.3 備份（重點）

- NAS 的 RAID/快照只防硬盤壞和誤刪，**不防 NAS 被偷、火災、勒索軟件**。
- 3-2-1：資料庫每日 `pg_dump`（留在 VPS 或另一處）+ NAS 快照 + **一份異地副本**（第二台 NAS / 雲端對象存儲）。
- 恢復演練：至少每季度從快照恢復一個文件、從 dump 恢復一次資料庫到臨時庫。

---

## 11. 安全清單

- WireGuard：每台設備一對密鑰；離職/換機就刪 peer；私鑰只存在對應機器，`600`。
- SMB：專用 `erpstore`、最小共享權限、禁 guest、只開 SMB2+；445 不對公網。
- 憑證檔 `/etc/fnos-erp.cred` 權限 `600 root`；不要進 git、不要貼聊天。
- 備份 `/etc/wireguard/` 和金鑰到密碼管理器（換機要用）。
- fnOS 管理員帳號開兩步驗證（若支持），5666 只給 LAN。
- 日誌：確認沒有把 SMB 密碼寫進 deploy 日誌。

---

## 12. 實施排期

| 階段 | 內容 | 驗收 | 可回滾 |
|---|---|---|---|
| P0 準備 | fnOS 建池/共享/帳號、開 SSH、RAID/快照、UPS | 局域網內另一台機能讀寫共享 | 是 |
| P1 隧道 | 兩端裝 WG、放行 UDP、握手 | `ping 10.66.0.2`、`iperf3` 達標 | 是（不影響 ERP） |
| P2 掛載 | VPS 裝 cifs-utils、fstab、哨兵、讀寫測速 | `df` 看到 NAS、dd 達標 | 是（還沒切換） |
| P3 遷移 | 預拷 → 停寫 → 增量 → 校驗 | 校驗零缺失 | 是（舊卷不動） |
| P4 切換 | 合入 compose/deploy 改動 → 部署 | 上傳/預覽/下載/ZIP 全過 | 是（改回卷） |
| P5 觀察 | 兩週監控、容量/延遲記錄 | 無 P1/P2 故障 | 是 |

P4 建議安排在**非工作時間**（例如週五晚），並提前在群里通知「圖片功能可能短暫不可用」。

---

## 13. 驗收清單

- [ ] `wg show` 雙向握手正常，`ping 10.66.0.2` 通
- [ ] `findmnt /mnt/fnos-erp` 指向 `//10.66.0.2/erp-storage`
- [ ] `df -h /mnt/fnos-erp` 顯示 NAS 容量
- [ ] `dd` 寫入 ≥ 30 MB/s，4 MB 文件往返 < 1.5 s
- [ ] `.storage-ok` 存在，容器健康檢查通過
- [ ] 上傳票據原圖 → 文件出現在 NAS；預覽、下載、ZIP 導出正常
- [ ] 考勤卡掃描上傳正常（走同一條存儲）
- [ ] 刪除一張圖 → NAS 上物理文件按去重規則刪除
- [ ] 模擬 NAS 斷電：ERP 其他功能可用、圖片報錯清晰；恢復後自動重掛
- [ ] 部署一次（CI）通過，且沒有把 compose 改回 named volume
- [ ] 監控/告警能收到「握手超時」「容量 > 80%」

---

## 14. 待確認（動手前請回答）

1. **辦公室上行帶寬**是多少？VPS 到辦公室的實測 RTT？（決定 20 MB 文件能否接受）
2. NAS 現在**已有多少 ERP 圖片、總大小**？是否已有 RAID/快照？
3. VPS 的雲廠商安全組能否放行 **UDP 51820**？有沒有隻允許 TCP 的限制？
4. 能接受「NAS 或辦公室斷網時，圖片功能不可用」嗎？還是必須本地也能看圖（那要選方案 B/加緩存）？
5. fnOS 是否能開 SSH、是否有 Docker？（決定 WG 用原生還是容器）
6. 是否現在就把 §7 的 compose/deploy 改動提交？**建議等 P1/P2 驗收通過再合**，否則下一次 CI 部署會因掛載不存在而失敗。

---

## 附：實施後要同步的文檔

- `specs/domain/storage.md`：補一句「生產 `Storage:RootPath` 是 fnOS NAS 的 CIFS 掛載，不是本地卷」。
- `specs/tech-stack.md` 的 DevOps 表：補 WireGuard / CIFS（基礎設施，不是應用依賴）。
- `deploy/README.md`：補 NAS 掛載的前置條件、故障處理、備份位置。
