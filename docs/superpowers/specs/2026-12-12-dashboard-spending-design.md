# 工作台支出儀表盤 設計規格

- 日期：2026-12-12
- 狀態：已實作（2026-12-12，決策見 §7；實作 commit `f774568`..`a97d262` + `31b95a7`）
- 相關文檔：[design-system.md](../../../specs/design-system.md)、[accounting.md](../../../specs/domain/accounting.md)、[status.md](../../../specs/status.md)

## 1. 背景與目標

工作台（`/`，`frontend/src/views/DashboardView.vue`）目前只有標題橫幅 + 考勤／會計／文件三張「待接入」模塊卡，沒有任何數字。

這次把工作台預設畫面換成**支出主視圖**：Admin 一進來就看到本月花多少、花在哪些分類、哪一天花得最多。布局用 B 方案「大趨勢 + 分類排行 + 日曆」。

**非目標（本階段不做）**：收入／利潤統計、考勤薪酬圖表、自訂任意區間、票據明細鑽取、非 HKD 匯總（全部換算成 HKD 再統計）。

## 2. 角色與權限

| 角色 | 工作台顯示 |
|------|-----------|
| Admin | 支出主視圖（KPI + 趨勢 + 排行 + 日曆） |
| 非 Admin | 保留現有三張模塊卡（不顯示圖表，避免 403 與空圖） |

會計模組本身就是 `RequireAuthorization("admin")`，統計端點同樣只給 Admin。

## 3. 畫面結構

```
┌ 工作台  ·  2026年12月 ▾   ← / →  ┐   [12 筆票據待補匯率 · 去回填]
│ ┌────────┬────────┬────────┬────────┐
│ │本月支出 │票據數  │待補匯率│較上月  │  KPI 4 卡
│ │ HKD 8,432.10 │ 46 張 │ 12 張 │ +12.4% │
│ └────────┴────────┴────────┴────────┘
│ ┌────────────────────────┬───────────┐
│ │ 支出趨勢（近 12 個月）  │ 分類佔比   │
│ │ 折線，當月高亮          │ 環形+清單  │
│ └────────────────────────┴───────────┘
│ ┌──────────────────────────────────┐
│ │ 支出日曆（當月每日金額）           │
│ └──────────────────────────────────┘
│ ┌──────────────────────────────────┐
│ │ 地盤支出排行（當月，柱狀降序）     │
│ └──────────────────────────────────┘
```

- 月份切換：`◀ 2026年12月 ▶`，不允許選未來月份；預設香港時間當月。
- 響應式：≥1200px 趨勢 8/12 + 排行 4/12、日曆全寬；768–1200px 趨勢與排行各半、日曆全寬；<768px 全部單列，日曆格子只顯示金額（字號縮小）。
- 空狀態：當月無票據 → KPI 為 0、圖表區顯示「本月尚無支出記錄」、日曆照常顯示（全灰）。
- 載入失敗：上方 `el-alert` + 「重試」按鈕，不清空已顯示的舊數據。

### 3.1 KPI 卡

| 卡 | 值 | 說明 |
|----|----|------|
| 本月支出 | `HKD 8,432.10` | 當月 `HkdAmount` 合計，2 位小數 |
| 票據數 | `46 張` | 當月有 `ReceiptDate` 的票據張數 |
| 待補匯率 | `12 張` | 當月有金額但 `HkdAmount` 為空的票據數；>0 時卡片可點，跳匯率管理頁 |
| 較上月 | `+12.4%` / `—` | 與上月整月總額比較；上月為 0 或無數據顯示「—」 |

### 3.2 支出趨勢（折線）

- 近 12 個月（含當月）每月支出總額；當月點高亮 + 數據標籤。
- 折線主色 `#1D5BBF`，`areaStyle` 20% 透明漸層；x 軸 `2026-01 … 2026-12`；y 軸金額千分位。
- tooltip：`2026年12月 · HKD 8,432.10 · 46 張`。

### 3.3 分類排行（環形 + 清單）

- 當月按支出分類（`Receipt.Type`）聚合，降序；**前 7 類 + 「其他」**（第 8 類起合併），符合 design-system「環形限 5–8 類」。
- 環形中心顯示當月總額；圖例放右側清單：排名、分類名、筆數、金額、佔比進度條。
- 分類色板固定 8 色（順序固定，不隨數據變動），「其他」固定灰 `#9CA3AF`。
- 已停用／已刪除的分類仍按原 `SysDict` 名稱顯示（不因停用消失）。

### 3.4 支出日曆

- 當月 1 號到月末，按週排列，週日開始；每格：日期數字 + 當日合計（`-254.80` 這種帶負號風格不需，直接金額）。
- 有支出：深色文字 + 淺藍底 `#E8F0FC`；無支出：灰字 `#6B7280`；今日：藍色描邊。
- 點某天不跳轉（本階段純展示，見 §7）。
- 圖例：`HKD · 按票據日（ReceiptDate）分組`。

### 3.5 地盤支出排行（柱狀）

- 當月按地盤分類（`Receipt.SiteCategoryDictId`）聚合，降序，最多 10 個；`Receipt.SiteCategoryDictId` 為空歸「未指定」，固定排最後。
- 柱狀：主色 `#1D5BBF`，柱頂金額標籤（千分位、2 位小數），x 軸地盤名（過長截斷 + tooltip 全名），符合 design-system「各地盤支出對比：降序 + 柱頂數值」。
- 地盤層級（多層字典）只按票據直接掛的那一層聚合，不向上捲動。

## 4. 後端設計

### 4.1 端點

```
GET /api/accounting/stats/spending?month=2026-12     (Admin)
```

- `month` 格式 `yyyy-MM`，缺省 = 香港當月；早於 `2000-01` 或晚於當月 → 400 `月份不正確`。
- 回傳 `SpendingStatsDto`（camelCase）：

```jsonc
{
  "month": "2026-12",
  "monthStart": "2026-12-01",
  "monthEnd": "2026-12-31",
  "totalHkd": 8432.10,
  "receiptCount": 46,
  "pendingRateCount": 12,
  "previousMonthTotalHkd": 7500.00,   // null = 上月無數據
  "daily": [ { "date": "2026-12-01", "totalHkd": 254.80, "count": 3 } ],  // 整月每天，無支出補 0
  "monthlyTrend": [ { "month": "2026-01", "totalHkd": 5230.00 } ],        // 近 12 個月，含當月
  "categories": [ { "dictId": "…", "name": "餐飲", "totalHkd": 2545.77, "count": 35, "share": 0.30 } ],
  "sites": [ { "dictId": null, "name": "未指定", "totalHkd": 3200.00, "count": 12 } ]  // 降序，未指定固定最後
}
```

> `sites` 固定回傳並畫柱狀（§3.5），降序最多 10 個。

### 4.2 聚合規則

- 只統計 `HkdAmount != null` 的票據；`ReceiptDate` 為 `null` 不計（票據數也只算有日期的）。
- 按 `ReceiptDate`（`DateOnly`）分組，不存在時區換算問題。
- 總額：各票據已折算的 `HkdAmount` 相加，最後一次 `decimal.Round(x, 2, MidpointRounding.ToEven)`。
- 待補匯率張數：`Amount != null && CurrencyCode != null && HkdAmount == null && ReceiptDate` 在當月。
- 較上月：上一個自然月整月總額；為 0 或無票據 → `null`。
- 分類／地盤名稱 join `sys_dict`；字典缺失顯示 `未分類`；地盤為空歸「未指定」。
- 四次 `GroupBy` 聚合查詢（daily / categories / sites / trend），都走 `IQueryable` 由資料庫聚合，不把票據載入記憶體。
- 索引：暫不加（資料量小，簡單優先）；若單月票據超過 5 萬再評估 `(ReceiptDate)` 索引。

### 4.3 檔案落點

- `backend/Features/Accounting/Repositories/ReceiptRepository.cs`：加 `SpendingStatsAsync(DateOnly monthStart, DateOnly monthEnd, CancellationToken)` 回傳聚合中間結果。
- `backend/Features/Accounting/Services/ReceiptService.cs`：加 `GetSpendingStatsAsync(string? month, CancellationToken)` 負責月份解析／校驗／補齊日曆與趨勢。
- `backend/Features/Accounting/Endpoints/AccountingEndpoints.cs`：加 `MapGet("/stats/spending", ...)`（`RequireAuthorization("admin")`）。
- 新 DTO 放 `backend/Features/Accounting/Contracts/`（若該目錄不可用則沿用現有 Endpoints 內部 record 風格）。

## 5. 前端設計

- 依賴：新增 `echarts`（tech-stack 已採納，唯一圖表庫）。**不引入 `vue-echarts`**（未列依賴）。
- 新增 `frontend/src/components/AppChart.vue`：props `option`、`height`；`onMounted` init、`watch(option, setOption, {deep:true})`、`ResizeObserver` 觸發 `resize()`、`onBeforeUnmount` dispose。
- 新增 `frontend/src/utils/dashboard.ts`（純函數，可測）：
  - `monthRange(month)` → `{ start, end }`
  - `buildCalendarCells(monthStart, daily)` → 含前置空白的格子陣列
  - `mergeTopCategories(categories, 7)` → Top 7 + 其他
  - `formatChange(current, previous)` → `+12.4%` / `—`
  - `topSites(sites, 10)` → 降序、最多 10 個、「未指定」最後
- `frontend/src/views/DashboardView.vue` 重寫：Admin → 圖表視圖；非 Admin → 原有模塊卡。
- `frontend/src/api/accounting.ts`：加 `getSpendingStats(month)`。
- 樣式只用設計系統 token（主色 `#1D5BBF`、淺底 `#E8F0FC`、背景 `#F5F7FA`、文字 `#1F2937/#6B7280`、圓角 8px），圖標 Lucide，不用 emoji。

## 6. 測試與驗收

**後端**
- `Accounting.Checks` 純函數：月份解析（`2026-12`、`2026-1`、`abc`、未來月）、上月比較 null 規則。
- 集成檢查（`--integration`）：種 4 張票據（本月兩張不同分類、上月一張、一張 `HkdAmount=null`，其中兩張掛不同地盤、一張不掛），斷言 `totalHkd`、`receiptCount`、`pendingRateCount`、`daily` 補 0 天數、`monthlyTrend` 長度 12、`categories` 降序與 share 合計 ≈ 1、`sites` 降序且「未指定」在最後。

**前端**
- `frontend/src/utils/dashboard.ts` 純函數檢查腳本（加到 `pnpm check`）。
- `vue-tsc` + `vite build` 通過。

**手動驗收**
1. Admin 登入 → 工作台 3 秒內出現數字；當月有票據時 KPI 與會計頁當月合計一致。
2. 切上一個月，KPI／趨勢／排行／日曆同步更新。
3. 斷網打開工作台 → 顯示錯誤提示與重試，不白屏。
4. 非 Admin 登入 → 仍是三張模塊卡，不發統計請求。
5. 1440×900 首屏能看到 KPI + 趨勢 + 排行；768 寬為單列可滾動。

## 7. 已定決策（2026-12-12）

- **大趨勢口徑**：近 12 個月月度折線（含當月），日曆負責當月每日，兩者互補。
- **地盤維度**：加「地盤支出排行」柱狀圖，日曆下方一行；`sites` 一定回傳。
- **點擊跳轉**：純展示，日曆／分類／地盤都不跳轉；會計頁 query 預填另案。

## 8. 分期建議

- **P1（本次）**：後端 stats 端點 + 工作台 KPI／趨勢／分類排行（含空狀態、錯誤態、權限分流）。
- **P2（本次）**：支出日曆 + 地盤支出排行。
- **P3（另案）**：考勤薪酬卡片與工數趨勢（需要新的 attendance stats 端點）。


