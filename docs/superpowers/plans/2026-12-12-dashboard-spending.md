# 工作台支出儀表盤 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use subagent-driven-development (recommended) or executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 把工作台從靜態模塊卡換成 Admin 專用的支出儀表盤：本月 KPI、近 12 個月趨勢、分類佔比、支出日曆、地盤支出排行。

**Architecture:** 後端在 Accounting 模組加一個聚合查詢（`GET /api/accounting/stats/spending`，Admin），由 Repository 用 `IQueryable` 在資料庫分組、Service 負責月份解析與補齊日曆／趨勢；前端新增 `AppChart.vue` 包 ECharts，`DashboardView.vue` 依角色分流，純計算邏輯抽到 `utils/dashboard.ts` 以便無框架測試。

**Tech Stack:** ASP.NET Core minimal API + EF Core（PostgreSQL）、xUnit-free 自寫 Checks、Vue 3 + Element Plus + ECharts、pnpm。

**Spec:** `docs/superpowers/specs/2026-12-12-dashboard-spending-design.md`

## Global Constraints

- 圖表庫只准用 `echarts`；**不得**引入 `vue-echarts`、第二個 UI 庫或測試框架（`specs/tech-stack.md` 未列的一律禁止）。
- 資料庫一律不建 FOREIGN KEY；新增查詢不得依賴 FK 或 `Include` 的導航外鍵約束。
- 統計端點只給 Admin（沿用 `RequireAuthorization("admin")`），非 Admin 前端不得發請求。
- 時間一律按 UTC+08:00（香港／北京同一時區）；後端「今天」用 `ExchangeRateRules.HkToday(DateTime.UtcNow)`，前端用 `utils/time.ts` 的 `formatBeijingDate` 系列，禁用瀏覽器本地時區方法。
- 金額：後端 `decimal`，最後一次 `decimal.Round(x, 2, MidpointRounding.ToEven)`；前端顯示千分位 + 2 位小數。
- 樣式只用設計系統 token：主色 `#1D5BBF`、淺底 `#E8F0FC`、背景 `#F5F7FA`、文字 `#1F2937` / `#6B7280`、圓角 8px；圖標用 Lucide，不用 emoji。
- 驗證命令依序跑，且三個 Checks 共用 Release 輸出、**不可並行**：`pwsh -File scripts/check.ps1`、`dotnet run --project tests/Accounting.Checks/Accounting.Checks.csproj -c Release -- --integration`、`pnpm -C frontend run check`、`pnpm -C frontend run build`。

## Review Focus

1. **上月無數據**：上月無票據或總額為 0 時，KPI 必須顯示「—」，不得出現 `Infinity%`、`NaN%` 或 `+100%`。
2. **日曆補零**：當月每一天都要有一格——1 號前的空白、2 月 28/29 天、30 與 31 天月份、以及跨年 12 月→1 月，不得缺格或多格。
3. **待補匯率票據**：`HkdAmount` 為 null 的票據不得計入金額，且「票據數」與分類筆數的合計口徑要能對得上（票據數含待補，分類筆數不含）。
4. **12 個月跨年**：1 月時趨勢區間是 `2025-02 … 2026-01`，月份標籤不得重複、錯位或出現 13 個點。
5. **分類超過 8 類**：Top 7 + 「其他」，佔比合計 100%，「其他」固定在最後且不參與排名。

---

## File Structure

**後端**
- Create `backend/Features/Accounting/Services/SpendingMonth.cs` — 月份字串解析、當月區間、近 12 個月起點（純函數）。
- Create `backend/Features/Accounting/Services/SpendingStats.cs` — 對外 DTO（`SpendingStatsDto` 等）與 Repository 中間結果（`SpendingAggregates`）。
- Modify `backend/Features/Accounting/Repositories/ReceiptRepository.cs` — 加 `SpendingStatsAsync`，四次 DB 聚合。
- Modify `backend/Features/Accounting/Services/ReceiptService.cs` — 加 `GetSpendingStatsAsync` 組裝（補日曆、算 share、Top 不截斷）。
- Modify `backend/Features/Accounting/Endpoints/AccountingEndpoints.cs` — 加 `MapGet("/stats/spending", ...)`。
- Modify `tests/Accounting.Checks/Program.cs` — 加月份解析純檢查。
- Modify `tests/Accounting.Checks/IntegrationChecks.cs` — 加統計端點集成檢查。

**前端**
- Create `frontend/src/components/AppChart.vue` — ECharts 薄包裝。
- Create `frontend/src/utils/dashboard.ts` — 日期／日曆／Top-N／環比純函數。
- Create `frontend/scripts/check-dashboard.ts` — 純函數檢查。
- Modify `frontend/package.json` — `check` 串接新腳本。
- Modify `frontend/src/api/accounting.ts` — `getSpendingStats`。
- Modify `frontend/src/views/DashboardView.vue` — Admin 圖表視圖；非 Admin 保持原模塊卡。

**文檔**
- Modify `specs/status.md`、`specs/architecture.md`、`specs/design-system.md`（新增圖表用法時）。

---

### Task 1: 月份解析純函數

**Files:**
- Create: `backend/Features/Accounting/Services/SpendingMonth.cs`
- Test: `tests/Accounting.Checks/Program.cs`

**Interfaces:**
- Consumes: 無。
- Produces:
  - `SpendingMonth.TryParse(string? month, DateOnly today, out DateOnly start, out DateOnly end, out string? error) : bool`
  - `SpendingMonth.TrendStart(DateOnly monthStart, int months = 12) : DateOnly`（回傳 12 個月窗口的第一天）

- [ ] **Step 1: 寫失敗的檢查**

在 `tests/Accounting.Checks/Program.cs` 既有純檢查區塊後加（`check(...)` 是現有斷言 helper）：

```csharp
// 月份解析：缺省用香港當月；格式錯、未來月、太早的月都要拒
var today = new DateOnly(2026, 12, 12);
check(SpendingMonth.TryParse(null, today, out var defStart, out var defEnd, out _), "null month = current");
check(defStart == new DateOnly(2026, 12, 1) && defEnd == new DateOnly(2026, 12, 31), "current month range");
check(SpendingMonth.TryParse("2026-02", today, out var febStart, out var febEnd, out _)
      && febStart == new DateOnly(2026, 2, 1) && febEnd == new DateOnly(2026, 2, 28), "feb 28 range");
check(!SpendingMonth.TryParse("2026-1", today, out _, out _, out var fmt) && fmt == "月份格式不正確", "bad format");
check(!SpendingMonth.TryParse("2027-01", today, out _, out _, out var future) && future == "月份不能晚於當月", "future month");
check(!SpendingMonth.TryParse("1999-12", today, out _, out _, out var old) && old == "月份不能早於 2000-01", "too old");
check(SpendingMonth.TrendStart(new DateOnly(2026, 1, 1)) == new DateOnly(2025, 2, 1), "trend start across year");
check(SpendingMonth.TrendStart(new DateOnly(2026, 12, 1)) == new DateOnly(2026, 1, 1), "trend start same year");
```

- [ ] **Step 2: 跑檢查確認失敗**

Run: `dotnet run --project tests/Accounting.Checks/Accounting.Checks.csproj -c Release`
Expected: 編譯失敗 `The name 'SpendingMonth' does not exist`。

- [ ] **Step 3: 實作 `SpendingMonth`**

`TryParse` 用 `DateOnly.TryParseExact(month, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var first)` 判斷格式；月份用 `first.Year == today.Year && first.Month == today.Month` 比未來月（先比 `first > new DateOnly(today.Year, today.Month, 1)`）；`first < new DateOnly(2000, 1, 1)` 拒；`end = first.AddMonths(1).AddDays(-1)`。`error` 文案照 Step 1 字串逐字。`TrendStart` = `monthStart.AddMonths(-(months - 1))`。

- [ ] **Step 4: 跑檢查確認通過**

Run: `dotnet run --project tests/Accounting.Checks/Accounting.Checks.csproj -c Release`
Expected: `PASS`（`Account checks` 計數 +8）。

- [ ] **Step 5: Commit**

```bash
git add backend/Features/Accounting/Services/SpendingMonth.cs tests/Accounting.Checks/Program.cs
git commit -m "feat(accounting): add spending month parsing rules"
```

---

### Task 2: 統計聚合端點與集成檢查

**Files:**
- Create: `backend/Features/Accounting/Services/SpendingStats.cs`
- Modify: `backend/Features/Accounting/Repositories/ReceiptRepository.cs`
- Modify: `backend/Features/Accounting/Services/ReceiptService.cs`
- Modify: `backend/Features/Accounting/Endpoints/AccountingEndpoints.cs`
- Test: `tests/Accounting.Checks/IntegrationChecks.cs`

**Interfaces:**
- Consumes: `SpendingMonth.TryParse`、`SpendingMonth.TrendStart`（Task 1）。
- Produces:
  - `ReceiptRepository.SpendingStatsAsync(DateOnly monthStart, DateOnly monthEnd, DateOnly trendStart, DateOnly prevStart, DateOnly prevEnd, CancellationToken ct = default) : Task<SpendingAggregates>`
  - `ReceiptService.GetSpendingStatsAsync(string? month, CancellationToken ct = default) : Task<SpendingStatsDto>`
  - `SpendingStatsDto(string Month, DateOnly MonthStart, DateOnly MonthEnd, decimal TotalHkd, int ReceiptCount, int PendingRateCount, decimal? PreviousMonthTotalHkd, IReadOnlyList<DailySpend> Daily, IReadOnlyList<MonthlySpend> MonthlyTrend, IReadOnlyList<CategorySpend> Categories, IReadOnlyList<SiteSpend> Sites)`
  - `DailySpend(DateOnly Date, decimal TotalHkd, int Count)`、`MonthlySpend(string Month, decimal TotalHkd)`
  - `CategorySpend(Guid DictId, string Name, decimal TotalHkd, int Count, decimal Share)`
  - `SiteSpend(Guid? DictId, string Name, decimal TotalHkd, int Count)`

- [ ] **Step 1: 寫失敗的集成檢查**

在 `tests/Accounting.Checks/IntegrationChecks.cs` 的票據測試段落之後加。沿用現有 `client`（已登入 Admin）與 `POST /api/accounting/receipts`；先用字典查詢取得兩個支出分類 id 與一個地盤 id（沿用既有 helper；沒有就地新增 `GetDictIdAsync(group, label)`）：

```csharp
// 儀表盤統計：本月 2 張（不同分類、其中 1 張待補匯率、1 張無地盤）、上月 1 張
var statsMonth = new DateOnly(2026, 12, 1);
// 種票據：日期 2026-12-03（分類 A，地盤 1，HKD 100）、2026-12-05（分類 B，無地盤，USD 無 HkdAmount）
//        日期 2026-11-20（分類 A，HKD 50）
var stats = await GetJsonAsync($"/api/accounting/stats/spending?month=2026-12");
check(stats.GetProperty("month").GetString() == "2026-12", "stats month echo");
check(stats.GetProperty("totalHkd").GetDecimal() == 100.00m, "stats total excludes pending");
check(stats.GetProperty("receiptCount").GetInt32() == 2, "stats count includes pending");
check(stats.GetProperty("pendingRateCount").GetInt32() == 1, "stats pending count");
check(stats.GetProperty("previousMonthTotalHkd").GetDecimal() == 50.00m, "stats previous month");
check(stats.GetProperty("daily").GetArrayLength() == 31, "stats daily fills whole month");
check(stats.GetProperty("monthlyTrend").GetArrayLength() == 12, "stats trend 12 months");
var cats = stats.GetProperty("categories");
check(cats[0].GetProperty("totalHkd").GetDecimal() == 100.00m && cats[0].GetProperty("share").GetDecimal() == 1.0m,
      "stats categories desc + share");
check(stats.GetProperty("sites")[0].GetProperty("name").GetString() != "未指定", "stats sites sorted");
var after = await GetJsonAsync("/api/accounting/stats/spending?month=2027-01");
check(after is null, "future month rejected");  // GetJsonAsync 對 400 回 null
```

- [ ] **Step 2: 跑集成檢查確認失敗**

Run: `pwsh -File scripts/check.ps1` 先建置，再 `dotnet run --project tests/Accounting.Checks/Accounting.Checks.csproj -c Release -- --integration`
Expected: `404` / 斷言失敗（端點不存在）。

- [ ] **Step 3: 加 DTO 與 Repository 聚合**

`SpendingStats.cs` 定義上述 record（`Share` 為 0–1 小數，4 位）；另加內部 `SpendingAggregates(List<DailySpend> Daily, List<MonthlySpend> Trend, List<CategorySpend> Categories, List<SiteSpend> Sites, decimal TotalHkd, int ReceiptCount, int PendingRateCount, decimal? PreviousMonthTotalHkd)`。

`ReceiptRepository.SpendingStatsAsync` 全部用 `IQueryable`（`db.Receipts.AsNoTracking()`），基準 `query = db.Receipts.Where(r => r.HkdAmount != null)`：
- 當月總額／筆數：一次查詢取 `(decimal?)Sum`、`Count`（筆數用**不篩 HkdAmount** 的當月查詢）。
- `daily`：`GroupBy(r => r.ReceiptDate!.Value).Select(g => new DailySpend(g.Key, g.Sum(...), g.Count()))`。
- `categories`：`GroupBy(r => r.Type).Select(g => new { g.Key, Label = g.Select(x => x.TypeDict.Label).First(), Total = g.Sum(x => x.HkdAmount!.Value), Count = g.Count() })`，按 Total 降序；`Share` 由 Service 算。
- `sites`：`GroupBy(r => r.SiteCategoryDictId)`，`Name = g.Key == null ? "未指定" : g.Select(x => x.SiteCategoryDict!.Label).First()`；排序在 Service。
- `trend`：`r.ReceiptDate >= trendStart && r.ReceiptDate <= monthEnd`，`GroupBy(r => new { r.ReceiptDate!.Value.Year, r.ReceiptDate!.Value.Month })` → `$"{y:D4}-{m:D2}"`。
- `pending`：`Amount != null && CurrencyCode != null && HkdAmount == null` 且日期在當月，`Count()`。
- `previous`：`prevStart..prevEnd` 且 `HkdAmount != null`，`(decimal?)Sum`；無票據回 null。

EF 對 `GroupBy` + `First()` 於導航屬性可能生成 N+1；若 `ToQueryString()` 顯示多段查詢，改成先取 `(Type, Total, Count)` 再一次性 `db.SysDicts.Where(d => ids.Contains(d.Id))` 補名稱。

- [ ] **Step 4: Service 組裝 + Endpoint**

`ReceiptService.GetSpendingStatsAsync(string? month, CancellationToken ct = default)`：
1. `SpendingMonth.TryParse(month, ExchangeRateRules.HkToday(DateTime.UtcNow), out var start, out var end, out var error)`；失敗 `throw new InvalidOperationException(error!)`（由 `ExceptionProblemFilter` 轉 400）。
2. `prevStart = start.AddMonths(-1)`、`prevEnd = start.AddDays(-1)`、`trendStart = SpendingMonth.TrendStart(start)`。
3. 取 `SpendingAggregates`；`daily` 補齊整月每一天（缺的 `new DailySpend(day, 0m, 0)`）；`monthlyTrend` 補齊 12 個月（缺的 `0m`，月份字串由 `trendStart.AddMonths(i)` 生成，不可用 GroupBy 的鍵順序）。
4. `share = totalHkd == 0 ? [] : Math.Round(total / totalHkd, 4, MidpointRounding.ToEven)`（除不盡的尾差留在最大分類，合計 1.0000）。
5. `sites`：按 `TotalHkd` 降序，`DictId == null` 固定最後。
6. `totalHkd` 最後 `Round(...,2,ToEven)`。

Endpoint 加在 `group.MapGet("/receipts/export", ...)` 之前：
```csharp
group.MapGet("/stats/spending", async (string? month, ReceiptService service) =>
    TypedResults.Ok(await service.GetSpendingStatsAsync(month)));
```

- [ ] **Step 5: 跑集成檢查確認通過**

Run: `dotnet run --project tests/Accounting.Checks/Accounting.Checks.csproj -c Release -- --integration`
Expected: `PASS: … isolated PostgreSQL/API/ZIP checks`，新增統計斷言全過。

- [ ] **Step 6: Commit**

```bash
git add backend/Features/Accounting tests/Accounting.Checks/IntegrationChecks.cs
git commit -m "feat(accounting): add monthly spending stats endpoint"
```

---

### Task 3: 前端日曆與 Top-N 純函數

**Files:**
- Create: `frontend/src/utils/dashboard.ts`
- Create: `frontend/scripts/check-dashboard.ts`
- Modify: `frontend/package.json`

**Interfaces:**
- Consumes: `utils/time.ts` 的 `formatBeijingDate`（不新增日期庫）。
- Produces:
  - `monthRange(month: string): { start: string; end: string }`
  - `addMonths(month: string, delta: number): string`
  - `monthLabel(month: string): string` → `2026年12月`
  - `buildCalendarCells(month: string, daily: DailySpend[]): CalendarCell[]`，`CalendarCell = { date: string | null; day: number; amount: number }`，`date: null` 為前置空白
  - `mergeTopCategories(categories: CategorySpend[], max = 7): CategorySpend[]`（「其他」`dictId: 'other'`）
  - `formatChange(current: number, previous: number | null): string`
  - `topSites(sites: SiteSpend[], max = 10): SiteSpend[]`

- [ ] **Step 1: 寫失敗的檢查**

`frontend/scripts/check-dashboard.ts` 沿用 `check-settings.ts` 的 `check(condition, message)` 寫法，Node `--experimental-strip-types` 直接 import。斷言：

```ts
check(monthRange('2026-02').end === '2026-02-28', 'feb end')
check(monthRange('2024-02').end === '2024-02-29', 'leap feb end')
check(monthRange('2026-12').end === '2026-12-31', 'dec end')
check(addMonths('2026-01', -1) === '2025-12' && addMonths('2026-12', 1) === '2027-01', 'month arithmetic')
check(monthLabel('2026-12') === '2026年12月', 'month label')

// 2026-12-01 是週二 → 前置 2 格（週日起）
const cells = buildCalendarCells('2026-12', [{ date: '2026-12-05', totalHkd: 12.5, count: 1 }])
check(cells.length === 2 + 31, 'calendar cells padded')
check(cells[0].date === null && cells[1].date === null, 'leading blanks')
check(cells[2].date === '2026-12-01' && cells[2].amount === 0, 'first day')
check(cells[6].date === '2026-12-05' && cells[6].amount === 12.5, 'amount mapped')

const merged = mergeTopCategories(Array.from({ length: 10 }, (_, i) => ({
  dictId: `d${i}`, name: `c${i}`, totalHkd: 100 - i, count: 1, share: 0.1,
})))
check(merged.length === 8 && merged[7].dictId === 'other' && merged[7].totalHkd === 276, 'top7 + other')

check(formatChange(120, 100) === '+20.0%', 'change up')
check(formatChange(80, 100) === '-20.0%', 'change down')
check(formatChange(80, null) === '—', 'change no base')
check(formatChange(80, 0) === '—', 'change zero base')
check(topSites([{ dictId: null, name: '未指定', totalHkd: 9, count: 1 },
                { dictId: 'a', name: 'A', totalHkd: 5, count: 1 },
                { dictId: 'b', name: 'B', totalHkd: 7, count: 1 }])[2].name === '未指定', 'unspecified last')
```

- [ ] **Step 2: 接進 `pnpm check` 並跑**

在 `frontend/package.json` 的 `check` 尾端加 `&& node --experimental-strip-types scripts/check-dashboard.ts`。
Run: `pnpm -C frontend run check`
Expected: 失敗（`Cannot find module '../src/utils/dashboard.ts'`）。

- [ ] **Step 3: 實作 `utils/dashboard.ts`**

月份字串一律 `YYYY-MM`；`monthRange` 用 `new Date(Date.UTC(y, m, 0)).getUTCDate()` 取月末；`buildCalendarCells` 用 `new Date(Date.UTC(y, m - 1, 1)).getUTCDay()` 算前置格數，`daily` 轉 `Map` 查值；`formatChange` 先判 `previous == null || previous === 0` 回 `'—'`，否則 `((current - previous) / previous * 100).toFixed(1)` 加正負號（負數自帶 `-`，勿重複）；`mergeTopCategories` 依 `totalHkd` 降序，前 `max` 保留，其餘合併 `{ dictId: 'other', name: '其他', totalHkd, count, share }`，合計為 0 時回空陣列。

- [ ] **Step 4: 跑檢查確認通過**

Run: `pnpm -C frontend run check`
Expected: 全過（含新增 17+ 項）。

- [ ] **Step 5: Commit**

```bash
git add frontend/src/utils/dashboard.ts frontend/scripts/check-dashboard.ts frontend/package.json
git commit -m "feat(dashboard): add calendar and ranking helpers"
```

---

### Task 4: ECharts 包裝組件

**Files:**
- Create: `frontend/src/components/AppChart.vue`
- Modify: `frontend/package.json`（依賴）

**Interfaces:**
- Consumes: `echarts`。
- Produces: `<AppChart :option="opt" height="280px" />`（`option: EChartsOption`，`height` 預設 `280px`）。

- [ ] **Step 1: 安裝依賴**

Run: `pnpm -C frontend add echarts`（沙箱擋網路時用放寬權限重跑同一條命令）
Expected: `package.json` 出現 `"echarts": "^6…"`（實際最新版），只此一個新增依賴。

- [ ] **Step 2: 寫組件**

`AppChart.vue`：`useTemplateRef` 取 `el`；`onMounted` `echarts.init(el, undefined, { renderer: 'canvas' })`；`watch(() => props.option, (opt) => chart?.setOption(opt, true), { deep: true })`；`ResizeObserver` 呼叫 `chart.resize()`；`onBeforeUnmount` disconnect + `chart.dispose()`。容器 `:style="{ height: props.height }"`、`width: 100%`。`defineOptions({ name: 'AppChart' })`。

- [ ] **Step 3: 型別與建置驗證**

Run: `pnpm -C frontend run build`
Expected: `vue-tsc` 無錯、`✓ built`。

- [ ] **Step 4: Commit**

```bash
git add frontend/src/components/AppChart.vue frontend/package.json pnpm-lock.yaml
git commit -m "feat(dashboard): add echarts wrapper component"
```

---

### Task 5: 工作台 KPI、趨勢、分類排行

**Files:**
- Modify: `frontend/src/api/accounting.ts`
- Modify: `frontend/src/views/DashboardView.vue`

**Interfaces:**
- Consumes: `getSpendingStats(month?: string)`、`mergeTopCategories`、`formatChange`、`AppChart`（Tasks 2–4）。
- Produces: `SpendingStatsDto` 前端型別（欄位與後端 camelCase 一致）。

- [ ] **Step 1: 加 API 型別與函式**

`api/accounting.ts` 加：

```ts
export interface SpendingStatsDto {
  month: string
  monthStart: string
  monthEnd: string
  totalHkd: number
  receiptCount: number
  pendingRateCount: number
  previousMonthTotalHkd: number | null
  daily: { date: string; totalHkd: number; count: number }[]
  monthlyTrend: { month: string; totalHkd: number }[]
  categories: { dictId: string; name: string; totalHkd: number; count: number; share: number }[]
  sites: { dictId: string | null; name: string; totalHkd: number; count: number }[]
}

export const getSpendingStats = (month?: string) =>
  request.get<SpendingStatsDto>('/accounting/stats/spending', { params: month ? { month } : {} })
```

- [ ] **Step 2: 改 `DashboardView.vue` 骨架**

`auth.isAdmin` 為 false 時整段沿用現有模塊卡（含 hero）；為 true 時渲染新視圖：標題列（`工作台` + 月份切換 `◀ 2026年12月 ▶`）→ KPI 網格 4 卡 → 趨勢卡（`AppChart` 折線）→ 分類卡（`AppChart` 環形 + 右側排行清單）。資料 `ref<SpendingStatsDto | null>`、`loading`、`error`；`watchEffect` 於 `month` 變更時 `load()`；`catch` 設 `error = '載入失敗'` 並保留舊 `stats`。

- [ ] **Step 3: 圖表 option**

趨勢：`xAxis.category` 為 `monthlyTrend.map(m => m.month)`，`series[0]` `type: 'line'`、`smooth: true`、`symbol: 'circle'`、`areaStyle: { opacity: 0.2 }`、`color: '#1D5BBF'`、`itemStyle`/`lineStyle` 同色，`grid` 留白 `{ left: 8, right: 16, top: 24, bottom: 8, containLabel: true }`，`tooltip.trigger: 'axis'`，`yAxis.axisLabel.formatter` 千分位。
分類：`series[0]` `type: 'pie'`、`radius: ['58%', '80%']`，`label` 關閉、中心 `graphic` 文字為 `HKD` + 總額，色板 `['#1D5BBF','#2E73E8','#5B9BF0','#8FBDF6','#B7D2FA','#D3E3FC','#E8F0FC','#9CA3AF']`（8 色固定，最後一色給「其他」）。

- [ ] **Step 4: 建置驗證**

Run: `pnpm -C frontend run build`
Expected: 通過。

- [ ] **Step 5: Commit**

```bash
git add frontend/src/api/accounting.ts frontend/src/views/DashboardView.vue
git commit -m "feat(dashboard): show spending KPIs, trend and category ranking"
```

---

### Task 6: 支出日曆與地盤排行

**Files:**
- Modify: `frontend/src/views/DashboardView.vue`

**Interfaces:**
- Consumes: `buildCalendarCells`、`topSites`、`AppChart`。
- Produces: 無（葉節點）。

- [ ] **Step 1: 日曆區塊**

`el-calendar` 不用（需自訂金額格），用 CSS grid 7 列：表頭 `日 一 二 三 四 五 六`，格子顯示 `day` 與 `amount > 0 ? amount.toFixed(2) : ''`；`date === null` 渲染空 `<div>`；今日格（`date === formatBeijingDate(new Date())`）加 `outline: 2px solid #1D5BBF`；有金額格底色 `#E8F0FC`。

- [ ] **Step 2: 地盤柱狀**

`AppChart`：`xAxis.category` = `topSites(stats.sites).map(s => s.name)`，`axisLabel: { interval: 0, width: 90, overflow: 'truncate' }`；`series[0]` `type: 'bar'`、`barMaxWidth: 36`、`itemStyle.borderRadius: [4, 4, 0, 0]`、`label: { show: true, position: 'top', formatter: 千分位 }`；空資料顯示 `本月尚無支出記錄`。

- [ ] **Step 3: 空狀態與錯誤態**

`stats.totalHkd === 0` 時趨勢卡與排行卡顯示 `本月尚無支出記錄`（日曆照常）；`error` 時頂部 `el-alert type="error"` + 「重試」按鈕呼叫 `load()`；`pendingRateCount > 0` 時 KPI 卡點擊 `router.push('/system/basis/exchange-rates')`。

- [ ] **Step 4: 建置與純函數回歸**

Run: `pnpm -C frontend run build && pnpm -C frontend run check`
Expected: 全過。

- [ ] **Step 5: Commit**

```bash
git add frontend/src/views/DashboardView.vue
git commit -m "feat(dashboard): add spending calendar and site ranking"
```

---

### Task 7: 文檔同步與全量驗證

**Files:**
- Modify: `specs/status.md`、`specs/architecture.md`、`specs/domain/accounting.md`、`specs/design-system.md`
- Modify: `docs/superpowers/specs/2026-12-12-dashboard-spending-design.md`（狀態改「已實作」）

- [ ] **Step 1: 文檔**

`status.md`：Accounting 行補 `GET /api/accounting/stats/spending`（Admin，當月 KPI／12 個月趨勢／分類／地盤／日曆補零，`HkdAmount` 為空的票據不計金額）；前端行改「工作台支出儀表盤」。`architecture.md`：端點目錄樹加 `/stats/spending`。`domain/accounting.md`：加「工作台統計口徑」小節（只算 `HkdAmount` 非空、按 `ReceiptDate`、待補張數定義、Top7+其他、未指定地盤排最後）。`design-system.md` 圖表表加一行「工作台分類佔比環形：Top 7 + 其他，色板固定 8 色」與「工作台趨勢：近 12 個月折線，當月高亮」。

- [ ] **Step 2: 全量驗證（依序）**

```bash
pwsh -File scripts/check.ps1
dotnet run --project tests/Accounting.Checks/Accounting.Checks.csproj -c Release -- --integration
pnpm -C frontend run build
```

Expected: 全部綠；集成最後印 `PASS: N isolated … checks`（N 比現有 178 多）。

- [ ] **Step 3: Commit**

```bash
git add specs docs
git commit -m "docs: document dashboard spending stats"
```
