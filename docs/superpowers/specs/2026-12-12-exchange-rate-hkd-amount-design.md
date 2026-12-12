# 匯率基礎設施與票據港幣折算 — 設計規格

- 日期：2026-12-12
- 狀態：已實作（2026-12-12）
- 範圍：**Phase 1 匯率**（本次實作）；Phase 2 工作台儀表盤另列在文末，暫不細化
- 前置決策：見本文件「決策記錄」，來自 2026-12-12 的 brainstorming 對話

---

## 1. 背景與目標

票據目前按原幣種記錄金額（`Amount` + `CurrencyCode`），列表合計按幣種分開顯示，不做換算。要回答「這個月花了多少港幣」「哪個地盤支出最高」，必須先把不同幣種統一折算成港幣。

本次要交付的是**匯率數據基礎設施**：

1. 新增匯率表，保存「1 單位外幣 = X 港幣」的每日匯率，來源為公開 API，存庫後即為本地緩存。
2. 票據保存時自動折算港幣金額，寫入 `HkdAmount`、所用匯率、匯率日期三個欄位（**前端不渲染**，不動會計頁面）。
3. 基礎數據下新增「匯率」頁：只讀列表 + 手動「同步區間」+ 一鍵回填歷史票據。

## 2. 非目標

- 不做人工覆蓋匯率（來源單一，審計口徑一致）。
- 不改會計收據頁面的任何 UI（新增欄位不顯示）。
- 不做儀表盤/圖表（Phase 2）。
- 不做定時抓取任務，進頁面也不自動抓：只讀列表，由管理員按「同步區間」補齊。
- 不引入新依賴（`HttpClient` + `System.Text.Json` 已足夠，見 `specs/tech-stack.md`）。

## 3. 名詞

| 名詞 | 含義 |
|------|------|
| 本位幣 | 港幣 HKD。`RateToHkd = 1`，不進匯率表 |
| 外幣匯率 | 1 單位外幣可換多少港幣（如 1 CNY = 1.17247040 HKD） |
| 匯率日期 | 匯率**實際所屬**的交易日（API 回傳的 `date`，週末會回退到上一個交易日） |
| 待補票據 | 有金額、有幣種，但 `HkdAmount` 為空（抓不到匯率） |

## 4. 數據模型

### 4.1 新表 `sys_exchange_rates`

匯率是跨模組的基礎數據（會計折算、日後儀表盤都要用），跟 `sys_dict`、`sys_settings` 同層，所以表名用 `sys_` 前綴、代碼放 System 模塊；會計只「消費」它，不擁有它。

```csharp
// backend/Features/System/Entities/ExchangeRate.cs
public sealed class ExchangeRate
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string CurrencyCode { get; set; } = "";  // 三位大寫，不含 HKD
    public DateOnly RateDate { get; set; }          // 實際交易日
    public decimal RateToHkd { get; set; }          // 1 外幣 = X HKD，8 位小數
    public string Source { get; set; } = "ECB";     // 來源標識，頁面展示用
    public DateTime FetchedAt { get; set; }         // UTC
}
```

`ErpDbContext` 設定：

```csharp
entity.ToTable("sys_exchange_rates");
entity.Property(rate => rate.CurrencyCode).HasMaxLength(3).IsRequired();
entity.Property(rate => rate.RateToHkd).HasPrecision(18, 8);
entity.Property(rate => rate.Source).HasMaxLength(32).IsRequired();
entity.HasIndex(rate => new { rate.CurrencyCode, rate.RateDate }).IsUnique();
```

**不加導航屬性、不建 FK**（`AGENTS.md` 金科玉律 8）。唯一索引 `(CurrencyCode, RateDate)` 同時是冪等寫入的併發保護。

### 4.2 `accounting_receipts` 新增三欄

```csharp
public decimal? HkdAmount { get; set; }          // 折算後港幣，2 位小數
public decimal? ExchangeRate { get; set; }       // 折算所用匯率，8 位；HKD 票據寫 1
public DateOnly? ExchangeRateDate { get; set; }  // 匯率實際所屬交易日
```

精確度：`HkdAmount` 用 `HasPrecision(18, 2)`，`ExchangeRate` 用 `HasPrecision(18, 8)`。

三個欄位全部可空，理由是票據的日期/金額/幣種本身就可後補（`ReceiptService.UpdateAsync` 的註釋已說明）。`HkdAmount IS NULL` 就是「待補」，不需要額外狀態欄位。

不新增索引：待補統計與回填掃描都是低頻管理員操作，現有 `(ReceiptDate)` 索引足夠；資料量長大再說（簡單優先）。

### 4.3 遷移

- `dotnet ef migrations add AddExchangeRates`，然後**檢查檔名時間戳大於 `20261211171833_AddSystemSettings`**（`specs/status.md` 記錄過時間戳倒退導致 migration 順序錯亂的坑），不對就手動改成當天時間。
- 只加表、加欄位；沒有 FK，不需要 `DropConstraint` 補救。
- 不對既有資料做 UPDATE（歷史票據由回填端點處理）。

## 5. 匯率來源與抓取

### 5.1 API 契約（Frankfurter v2，ECB provider）

```
GET https://api.frankfurter.dev/v2/providers/ecb/rates?base=hkd&quotes=cny,usd&date=2026-12-11
```

```json
[
  {"date":"2026-12-11","base":"HKD","quote":"CNY","rate":0.8529},
  {"date":"2026-12-11","base":"HKD","quote":"USD","rate":0.12767}
]
```

- `rate` 是 **1 HKD 兌多少外幣**，與本地口徑互為倒數：`RateToHkd = round(1 / rate, 8)`。
- 週末／假日：API 自動回退到上一個交易日，並在 `date` 回傳實際日期（實測 2026-12-12 週六 → 回 2026-12-11）。
- 區間查詢：`&from=2026-11-12&to=2026-12-12`，只回交易日（週末不會有 row）。
- 選型理由：ECB 官方牌價、免 key、有記錄可查、允許存庫緩存；免費但無 SLA，所以本地庫是緩存與降級方案，不是即時代理。

### 5.2 客戶端

```csharp
// backend/Common/Infrastructure/ExchangeRates/FrankfurterClient.cs
public sealed record FrankfurterRate(DateOnly Date, string Currency, decimal Rate);

public sealed class FrankfurterClient(HttpClient http)
{
    public Task<IReadOnlyList<FrankfurterRate>> GetDayAsync(
        IReadOnlyCollection<string> currencies, DateOnly date, CancellationToken ct = default);
    public Task<IReadOnlyList<FrankfurterRate>> GetRangeAsync(
        IReadOnlyCollection<string> currencies, DateOnly from, DateOnly to, CancellationToken ct = default);
    public static IReadOnlyList<FrankfurterRate> Parse(string json); // 供 Checks 用
}
```

- 註冊方式照 `PublicHolidayClient`：`AddHttpClient<FrankfurterClient>`，`BaseAddress = https://api.frankfurter.dev/`，`Timeout = 10s`。
- 只用 `System.Text.Json`；解析失敗拋 `InvalidOperationException`，由服務層記日誌並降級。
- 不做重試：失敗即「這次抓不到」，下次保存/同步自然再試，重試會拖慢票據保存（票據保存是使用者等待的路徑）。

### 5.3 解析演算法（`ExchangeRateService.ResolveAsync`）

```
Resolve(amount, currency, receiptDate):
  amount 為 null 或 currency 為 null → null
  currency = 大寫去空白；不匹配 ^[A-Z]{3}$ → null
  target = receiptDate ?? 香港今天（UTC + 8）
  currency == "HKD" → (rate 1, date = target, amount = amount)

  # 1. 本地優先
  row = SELECT ... WHERE CurrencyCode = currency AND RateDate <= target
        ORDER BY RateDate DESC LIMIT 1
  row 存在且 target - row.RateDate <= 7 天 → 用它

  # 2. 才打 API（一次查該幣種）
  api = 抓 date=target
  空結果或例外 → null（記 Warning）
  寫入/忽略重複 → 用它（日期取 API 回傳的實際交易日）

  return (rate, 實際匯率日期, round(amount × rate, 2))
```

- **7 天保鮮窗**：只解決週末與長週末的自動回退，不讓一條兩個月前的舊匯率冒充今天。超過 7 天說明數據斷了，寧可留「待補」等回填，也不要記錯。
- 查本地永遠 `RateDate <= target`：同一張 12-11 的票據，隔天再保存也不會改用更新（更晚）的匯率。
- 重複寫入靠唯一索引吸收（插入衝突就重查，不報錯）。

### 5.4 失敗處理

- 匯率抓不到**不能擋住票據保存**：`HkdAmount` 留空，票據照樣寫入，記 `LogWarning`（含幣種與日期，不含金額以外的個資）。
- 匯率頁同步失敗：`ElMessage.error`，已存數據照常顯示。
- 回填時單組失敗不中斷其餘：回傳 `failed` 計數。

## 6. 折算規則（純函數，可測）

```csharp
// backend/Features/System/Services/ExchangeRateRules.cs
public static class ExchangeRateRules
{
    public const int MaxStaleDays = 7;
    public static decimal ToHkd(decimal amount, decimal rateToHkd);   // decimal.Round(amount * rate, 2)
    public static decimal FromApiRate(decimal foreignPerHkd);         // decimal.Round(1 / rate, 8)
    public static bool IsUsable(DateOnly target, DateOnly rateDate);  // rateDate <= target && 差距 <= 7
    public static DateOnly ResolveDate(DateOnly? receiptDate, DateTime utcNow); // 無日期時用香港今天
}
```

- 捨入用 `decimal.Round`（銀行家捨入，與會計模組既有寫法一致）。
- `FromApiRate` 對 `rate <= 0` 拋 `InvalidOperationException`（防 API 髒數據）。
- `amount <= 0` 不折算（`UpdateAsync` 已經先擋掉 ≤ 0 的金額，這裡只做防禦）。
- 放 System 是因為它描述的是「匯率怎麼用」，跟匯率表同一個模塊；會計端只是呼叫。

## 7. 後端結構

| 檔案 | 職責 |
|------|------|
| `backend/Features/System/Entities/ExchangeRate.cs` | 實體（`sys_exchange_rates`） |
| `backend/Common/Infrastructure/ExchangeRates/FrankfurterClient.cs` | HTTP + JSON 解析（`Parse` 靜態可測） |
| `backend/Features/System/Services/ExchangeRateRules.cs` | 純折算規則 |
| `backend/Features/System/Services/ExchangeRateService.cs` | 本地查詢 / 抓取 / 落庫 / 回填 / 同步 |
| `backend/Features/System/Repositories/ExchangeRateRepository.cs` | `LatestAsync`、`InRangeAsync`、`UpsertManyAsync`、`PendingCountAsync`、`PendingReceiptsAsync` |
| `backend/Features/System/Endpoints/ExchangeRateEndpoints.cs` | 三個端點，掛在 `/api/system` 群組，逐個 `RequireAuthorization("admin")` |
| `backend/Program.cs` | System 模塊區塊加 `AddScoped<ExchangeRateRepository/Service>`；`AddHttpClient<FrankfurterClient>` 跟 `PublicHolidayClient` 放一起 |

`SystemEndpoints.cs` 裡加 `group.MapExchangeRateEndpoints();`，寫法照 `HolidayEndpoints`（`static void MapExchangeRateEndpoints(this RouteGroupBuilder group)`）。

方向：Accounting → System（`ReceiptService` 注入 `ExchangeRateService`）。反向不行，System 不認識票據實體，所以回填用的 `PendingReceiptsAsync` 放在 `ExchangeRateRepository` 裡直接查 `db.Receipts`（EF 可以跨模塊查同一個 DbContext，不新增跨模塊 service 依賴）。

### 7.1 端點

| 方法 | 路徑 | 用途 |
|------|------|------|
| GET | `/api/system/exchange-rates?from&to&currency` | 列表 + 待補張數 |
| POST | `/api/system/exchange-rates/sync` | 補齊區間內缺的交易日 |
| POST | `/api/system/exchange-rates/backfill` | 回填歷史票據港幣金額 |

**GET 列表**

```json
{
  "items": [
    { "date": "2026-12-11", "currency": "CNY", "rateToHkd": 1.17247040, "source": "ECB", "fetchedAt": "2026-12-12T00:12:03Z" }
  ],
  "pendingReceipts": 12,
  "lastFetchedAt": "2026-12-12T00:12:03Z"
}
```

- `from` / `to` 省略時預設近 30 天；`to` 晚於今天時夾到今天。
- `currency` 省略 = 全部；`pendingReceipts` 不受 `currency` 篩選影響（它是全域待補數）。
- 純讀，不觸發抓取（GET 不寫庫）。

**POST /sync**

```json
{ "from": "2026-11-12", "to": "2026-12-12" }
```

回 `{ "stored": 40, "skipped": 2, "failedDays": 0 }`。

- 幣種集合 = `CNY`、`USD` ∪（待補票據用到的其他幣種）。
- 一次呼叫同時要 `quotes=cny,usd`；其他幣種另一次呼叫。
- 單次區間上限 366 天，超過拋 `InvalidOperationException("同步區間最多 366 天")`。
- 已存在的 `(幣種, 日期)` 直接略過（`skipped`）。
- 整個區間 API 失敗 → `failedDays` 記區間天數，不拋異常（頁面要能顯示既有數據）。

**POST /backfill**

```json
{ "from": null, "to": null }
```

回 `{ "updated": 12, "stillPending": 3, "failed": 0 }`。

- 掃 `Amount != null && CurrencyCode != null && HkdAmount == null`，可選按 `ReceiptDate` 限範圍（無日期的也掃）。
- 按 `(幣種, 目標日期)` 分組解析，每組一次 `ResolveAsync`；每 200 張 `SaveChanges`，避免一次載入全部。
- 不動 `Version`／`UpdatedAt`：這是系統補算，不是使用者修改，也不該跟使用者正在編輯的版本撞車（用 `ExecuteUpdateAsync` 或直接 `SaveChanges` 都行，但不要改 `Version`，否則前端手上的版本會失效）。**實作時優先用 `ExecuteUpdateAsync` 一次寫一組，避免載入實體。**

## 8. 票據保存整合點

只改 `ReceiptService.UpdateAsync`（`CreateAsync` 只帶 `DocumentTypeDictId`，沒有金額，無需折算）：

```csharp
receipt.Amount = request.Amount;
receipt.CurrencyCode = ...;
receipt.ReceiptDate = request.ReceiptDate;

var converted = await exchangeRates.ResolveAsync(receipt.Amount, receipt.CurrencyCode, receipt.ReceiptDate);
receipt.HkdAmount = converted?.Amount;
receipt.ExchangeRate = converted?.Rate;
receipt.ExchangeRateDate = converted?.RateDate;
```

- 放在 `repo.InTransactionAsync` **外面**：外部 HTTP 不能佔著資料庫交易。
- 金額或幣種為空 → 三欄清空（避免改了幣種還留著舊折算值）。票據日期為空時按「香港今天」折算，不是清空。
- 每次保存都重算（即使是同一張票據重存），因為金額/日期可能變了；同一目標日期會命中本地表，不重複打 API。

`ReceiptResponse` 與 `ReceiptDetail` 增加 `HkdAmount` / `ExchangeRate` / `ExchangeRateDate`，但**前端不讀不顯示**（僅供除錯與後續儀表盤）。

## 9. 前端匯率頁

- 檔案：`frontend/src/views/system/ExchangeRatesView.vue`
- 路由（`frontend/src/router/index.ts`，放在 `/system/basis/settings` 之後）：
  ```ts
  { path: 'system/basis/exchange-rates', name: 'system-exchange-rates',
    component: () => import('@/views/system/ExchangeRatesView.vue'), meta: { title: '匯率' } }
  ```
- 菜單（`MainLayout.vue` 的「基礎數據」子菜單，放在「假期日曆」之後）：
  ```html
  <el-menu-item index="system-exchange-rates" @click="router.push('/system/basis/exchange-rates')">
    <AppIcon name="banknote" :size="18" /><template #title>匯率</template>
  </el-menu-item>
  ```
  圖標 `banknote` 目前不在 `frontend/src/assets/icons/`（現有只有 27 個），需按 `specs/design-system.md` 的 Lucide 口徑新增一個 `banknote.svg`（Lucide 原始 path，stroke 1.5、currentColor，與其他圖標同格式）。回填按鈕用現成的 `refresh-cw`。
  並在 `activeMenu` 補 `if (route.path === '/system/basis/exchange-rates') return 'system-exchange-rates'`。
  菜單本身對管理員可見（「基礎數據」本來就在 `v-if="isAdmin"` 裡），後端再用 `admin` 授權兜底，與其他基礎數據頁一致。
- 版面（`specs/design-system.md` 的頁面骨架：白卡 8px 圓角 + `#F5F7FA` 背景）：
  - 標題列：`匯率` + 說明「來源 ECB（Frankfurter），只讀；1 單位外幣 = X 港幣，本位幣 HKD」
  - 工具列：日期範圍（`el-date-picker type="daterange"`，`value-format="YYYY-MM-DD"`，預設近 30 天）、幣種下拉（全部／人民幣 CNY／美元 USD）、「同步」按鈕（loading）、「回填歷史票據」按鈕（文字帶待補張數）
  - 表格：`日期`（YYYY-MM-DD）｜`幣種`（人民幣 / 美元）｜`匯率（1 外幣 = X HKD）`｜`來源`｜`抓取時間`（YYYY-MM-DD HH:mm:ss，`utils/time.ts`）。數值右對齊、等寬數字（`font-variant-numeric: tabular-nums`）。
  - 空狀態：`el-empty` 區分「這個區間還沒有匯率」與「載入失敗」，載入失敗不要把表格清空。
  - 不提供編輯/新增/刪除。
- 互動：
  - `onMounted`：只 `GET` 列表；不自動同步（避免開頁面就寫庫）。同步失敗只提示，不擋列表。
  - 改日期範圍 / 幣種：重新 `GET`（日期範圍變更時再 `POST /sync`）。
  - 「回填歷史票據」：`ElMessageBox.confirm` → `POST /backfill` → 提示 `已折算 N 張，仍有 M 張待補` → 重新 `GET` 刷新待補數。
- API：`frontend/src/api/system.ts` 加 `listExchangeRates(query)`、`syncExchangeRates(payload)`、`backfillReceiptHkd(payload)`（匯率屬基礎數據，跟假期日曆同一支 api 檔）。

## 10. 錯誤與可觀測性

- 匯率抓取失敗：`ILogger` Warning，帶 `Currency`、`Date`、`HttpStatus`（有就記），不記回應全文。
- 回填：Info 記 `updated / stillPending / failed`。
- 錯誤對前端一律走既有 `ExceptionProblemFilter` → ProblemDetails；新增業務異常用 `InvalidOperationException`。
- 健康：不加外部依賴健康檢查（沒 SLA 的免費源不該讓 `/health` 變紅）。

## 11. 測試

`tests/Accounting.Checks/Program.cs` 追加（純函數，不需要資料庫；該專案已引用 `MC.Erp.Features.System.*`，不需要改 csproj）：

1. `FrankfurterClient.Parse`：`[{date,base,quote,rate}]` → 正確映射；缺欄位/空陣列不炸。
2. `ExchangeRateRules.FromApiRate(0.8529m) == 1.17247040m`（8 位四捨五入）。
3. `ExchangeRateRules.ToHkd(1000m, 1.17247040m) == 1172.47m`；銀行家捨入案例（`0.005` → `0.00`、`0.015` → `0.02`）。
4. `ExchangeRateRules.IsUsable`：同一天、差 7 天 → true；差 8 天、晚於目標日 → false。
5. `ExchangeRateRules.ResolveDate(null, utc)`：`2026-12-12T15:00Z` → `2026-12-12`；`2026-12-12T17:00Z`（香港已 12-13）→ `2026-12-13`。
6. 抓取失敗：`new HttpClient(new StubHandler(HttpStatusCode.InternalServerError))` 建 `FrankfurterClient`，`GetDayAsync` 拋 `HttpRequestException`（stub handler 約 15 行，不引入測試套件）；服務層把異常吞成 null 並記 Warning，由 `--integration` 與手動驗收覆蓋。
7. `ExchangeRateRules.IsHkd`：`null`、`hkd`、` HKD ` 的判斷（HKD 票據不查表、不打 API）。

`--integration`（需 DB，可選）：保存一張 CNY 票據後 `HkdAmount` 非空且等於試算值；清空 `sys_exchange_rates` 後回填能把港幣金額補回。

## 12. 驗收標準

- [ ] 新增 CNY 票據（金額 1000、日期 2026-12-11）保存後，`HkdAmount = 1172.47`、`ExchangeRate` 有值、`ExchangeRateDate = 2026-12-11`。
- [ ] HKD 票據保存後 `HkdAmount = Amount`、`ExchangeRate = 1`，不產生匯率表記錄。
- [ ] 斷網（或改錯 BaseAddress）時保存依然成功，`HkdAmount` 為空，日誌有 Warning。
- [ ] 同一張票據保存兩次，匯率表不重複插入（唯一索引生效）。
- [ ] 匯率頁打開後區間內交易日都有數據；週末/假日沿用前一交易日匯率，頁面顯示的日期是實際交易日。
- [ ] 「回填歷史票據」把既有票據的港幣金額補齊，回傳待補張數正確。
- [ ] `pwsh -File scripts/check.ps1` 全綠；migration 檔名時間戳晚於 `20261211171833`。
- [ ] 會計收據頁面無任何視覺/行為變化。

## 13. 文檔同步清單（實作時一起改）

| 改了什麼 | 改哪裡 |
|----------|--------|
| 新端點、頁面入口 | `specs/status.md` 入口表與模組表 |
| 匯率、折算、待補語義 | `specs/domain/accounting.md` |
| 新表 `sys_exchange_rates`、票據三欄、目錄樹（System 模塊多一個資料夾） | `specs/architecture.md` |
| 外部服務（Frankfurter ECB） | `specs/tech-stack.md` |
| 新頁面樣式沿用 | 不需要改 `design-system.md`（已覆蓋） |
| `.http` 範例 | `backend/Features/System/Endpoints/system.http` |

## 14. Phase 2：工作台儀表盤（待定稿，不在本次範圍）

- 範圍：支出（會計收據，港幣折算後）+ 考勤薪酬（工數、實付人工）。
- 圖表庫：ECharts（`specs/tech-stack.md` 已採納，**尚未安裝**；需 `pnpm -C frontend add echarts` 並在 tech-stack 記錄版本）。
- 版面：方向 A（4 張 KPI + 2×2 圖表網格）為主；B 的「支出日曆」可作後續增量。定稿前再確認。
- 數據端點：`GET /api/dashboard/summary?month=YYYY-MM`（KPI + 月度趨勢 + 分類佔比 + 地盤 Top5），全部港幣口徑，來源就是本次折算好的 `HkdAmount`。
- KPI：本月支出、本月票據數、本月實付人工、本月工數（分開的「待補」提示）。

## 15. 決策記錄

| # | 決策 | 理由 |
|---|------|------|
| 1 | 匯率存本地表，按需抓取 | 免費源無 SLA；票據保存不能等外部 API；同一交易日只抓一次 |
| 2 | 存「1 外幣 = X HKD」8 位小數 | 與顯示口徑一致，折算只需一次乘法；8 位足以讓 HK$ 分位不漂 |
| 3 | 只保存 API 回傳的實際交易日 | 週末查 12-12 拿到的是 12-11 的價，記成 12-12 就假了 |
| 4 | 本地查找 7 天保鮮窗 | 覆蓋週末/長週末，又不會拿幾個月前的舊價冒充今天 |
| 5 | 抓不到就留空，不擋保存 | 資料可後補；回填端點兜底 |
| 6 | 匯率頁只讀 | 人工改匯率會讓審計口徑失真 |
| 7 | 回填不改 `Version` | 系統補算不該讓使用者手上的編輯版本失效 |
