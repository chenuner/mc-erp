# MC ERP

建築管理公司 ERP 系統。面向香港建築行業，涵蓋打卡考勤、薪酬計算、會計記賬、文件管理。

> 用 AI 改代碼請先讀 [AGENTS.md](AGENTS.md)；本 README 只寫「怎麼跑起來」。

## 項目結構

```
mc-erp/
├── AGENTS.md              # AI 編程入口（命令、金科玉律、任務路由）
├── specs/                 # 技術規範（唯一真理源）
│   ├── README.md          # specs 導航（按任務選讀）
│   ├── status.md          # 當前實現狀態
│   ├── tech-stack.md      # 技術棧規範
│   ├── architecture.md    # 架構：分層、模組、目錄、DB、API
│   ├── design-system.md   # 前端設計系統
│   └── domain/            # 各模組業務規則（改哪塊讀哪份）
│       ├── attendance.md  # 打卡、工數、薪酬、考勤卡
│       ├── accounting.md  # 收據、OCR、ZIP 提取
│       ├── storage.md     # 文件、MD5 去重、下載
│       └── system-dict.md # 字典層級、樹形下拉、分類篩選
├── docs/                  # 歷史記錄
│   ├── review-2026-11-28.md # 全專案審查的欠賬
│   └── archive/           # 歷史決策與未結項
├── backend/               # ASP.NET Core 後端
│   ├── Common/            # 公共基礎設施
│   ├── Features/          # 業務模組
│   │   ├── Identity/      # 用戶/角色/認證
│   │   ├── Attendance/    # 考勤/薪酬
│   │   ├── Accounting/    # 會計/收據
│   │   └── Storage/       # 文件/照片
│   ├── Data/              # DbContext
│   ├── Dockerfile          # 打包後端發布產物
│   ├── MC.Erp.slnx        # 唯一 .NET 解決方案入口
│   └── MC.Erp.csproj
├── frontend/              # Vue 3 前端
│   ├── Dockerfile          # 打包前端構建產物
│   ├── nginx.conf          # 靜態文件及 API 代理
│   └── src/
│       ├── api/           # API 接口
│       ├── components/    # 通用組件
│       ├── views/         # 頁面
│       ├── stores/        # Pinia 狀態
│       └── router/        # 路由
├── tests/                 # 後端檢查程序
├── deploy/                # 初始化、部署腳本及操作說明
├── scripts/               # 本地驗證腳本
│   ├── check.ps1          # 一鍵 build + Checks + 前端建置
│   └── clean.ps1          # 倉庫清理（默認只掃描，-Apply 才刪）
├── docker-compose.yml     # 本地開發資料庫
├── docker-compose.prod.yml # 生產前端、後端及資料庫
├── global.json            # .NET SDK 版本
├── Directory.Build.props  # 全倉編譯設定
├── .editorconfig          # 格式約定
├── .gitignore
└── README.md
```

## 技術棧

### 後端
- **.NET 10 LTS** — ASP.NET Core Minimal API
- **PostgreSQL 16+** — 主數據庫
- **EF Core 10** — ORM，Code First
- **JWT** — 認證，Argon2id 密碼哈希
- **Serilog** — 日誌（Console + File）
- **Scalar.AspNetCore** — API 文檔

### 前端
- **Vue 3 + TypeScript** — 框架
- **Vite** — 構建工具
- **Pinia** — 狀態管理
- **Element Plus** — UI 組件庫
- **Axios** — HTTP 客戶端

完整技術棧規範見 [specs/tech-stack.md](specs/tech-stack.md)。

## 快速開始

### 環境要求
- .NET 10 SDK
- Node.js >= 20 + pnpm
- PostgreSQL 16+
- Docker

### 本地資料庫

在倉庫根目錄執行：

```bash
docker compose up -d postgres
```

開發資料庫使用 `localhost:5433`，資料庫名 `mc_erp`，用戶及密碼均為 `postgres`，與後端開發配置一致。前後端在本機執行，生產環境使用獨立的 `docker-compose.prod.yml`，不要混用。

### 啟動後端

```bash
cd backend
dotnet restore
dotnet run
```

後端服務運行在 `http://localhost:5209`（`https` profile 另開 `7224`），API 文檔在 `/scalar`。

> 本機 `dotnet run` 不需要配置 JWT 金鑰（`appsettings.Development.json` 帶開發專用金鑰）。直接跑 `bin/Release` 的 `MC.Erp.exe` 是 Production，讀不到 User Secrets 與 Development 配置，此時要設 `Jwt__SecretKey` 環境變數，否則啟動拋 `OptionsValidationException`（見 [JwtOptionsValidation.cs](backend/Common/Security/JwtOptionsValidation.cs)）。

### 啟動前端

```bash
cd frontend
pnpm install
pnpm run dev
```

前端運行在 `http://localhost:5173`。

### 部署

- Nginx 作為統一入口，轉發前端靜態文件和後端 API
- 後端端口不對外暴露

## 開發

### 添加新功能

1. 按 [AGENTS.md 的「任務 → 先讀哪份」](AGENTS.md#任務--先讀哪份按需讀不要一次全讀) 表讀對應的規範（架構 + 那個模組的業務規則），不用把 specs 全讀完
2. 在 `backend/Features/{ModuleName}/` 下按 Endpoints / Services / Entities / Repositories 分層
3. 在 `ErpDbContext` 中註冊實體
4. 在 `Program.cs` 中註冊 DI（本項目手動註冊，未用 Scrutor 掃描）
5. 跑 `pwsh -File scripts/check.ps1` 驗證，並照「改完要同步的文檔」更新 specs

> `check.ps1` 會先檢查後端是否在運行：`MC.Erp` 開著時 Debug 建置會鎖住 `MC.Erp.exe`，腳本會直接提示先關閉，不會留下只有警告的假成功。

### 清理倉庫

清理分兩支，各管一件事：

**1. `scripts/clean.ps1` — 清磁碟（只刪能重建的）**

```powershell
pwsh -File scripts/clean.ps1                        # 只掃描，列出每一項佔多少空間
pwsh -File scripts/clean.ps1 -Apply                 # 刪基本清理項（臨時目錄、日誌）
pwsh -File scripts/clean.ps1 -Apply -Deep           # 連建置產物一起刪（bin/obj/dist/node_modules）
pwsh -File scripts/clean.ps1 -Apply -Deep -KeepNodeModules   # 清產物但保留依賴
```

`backend/storage-files`（已上傳檔案本體）、`mc-erp-temp`（後端 TMP）、`appsettings*.json`、`.vs` 一律列在「保留不動」，腳本永遠不會刪。有檔案被執行中的後端鎖住時會標出來（`-Apply` 會顯示「被執行中的程序鎖住」），關掉後端重跑即可。刪完跑一次 `scripts/check.ps1` 確認。

**2. `repo-cleanup` 技能 — 找死代碼（不刪東西）**

配套掃描腳本 `%USERPROFILE%\.dsh\skills\repo-cleanup\scan.ps1` 只讀，列出：零引用的前端檔案、`api/*.ts` 零引用的匯出函數、`package.json` 沒用到的依賴、`assets` / `public` 沒用到的圖片、可能含明文帳密或自動登入的檔案，以及可重建產物的空間佔用（後三類與 `clean.ps1` 重疊，只是給人一眼看全）。

```powershell
pwsh -File "$env:USERPROFILE\.dsh\skills\repo-cleanup\scan.ps1" -Root .
```

在 DeepSeek Harness 裡直接說「**清理代碼倉庫**」就會走這套流程：先掃、按風險分組列清單、等你點名再刪。

### 數據庫遷移

```bash
cd backend
dotnet ef migrations add <MigrationName>
dotnet ef database update
```

## GitHub Actions

工作流位於 [.github/workflows/ci.yml](.github/workflows/ci.yml)，在 Pull Request 及手動觸發（**Actions → CI → Run workflow**）時執行，只負責建置與打包，不跑檢查。

- 後端：使用 .NET 10 進行 Release 構建，上傳發布產物。
- 前端：使用 Node.js 24、pnpm（版本見 `package.json` 的 `packageManager`），按鎖文件安裝依賴，執行 Vite 生產構建。
- 在默認分支手動觸發且建置成功後，GitHub runner 構建前後端鏡像並 `docker save`，透過 SSH 上傳後由伺服器 `docker load` 再啟動前端、後端及獨立的正式 PostgreSQL；PR 不部署。

本地驗證以 `scripts/check.ps1` 為準（建置 + Identity / Accounting Checks + 前端型別與建置）。首次伺服器初始化命令、GitHub Secrets / Variables 清單及登入方法見 [deploy/README.md](deploy/README.md)。

## License

MIT
