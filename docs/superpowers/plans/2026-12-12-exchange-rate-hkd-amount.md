# 港元折算匯率 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use subagent-driven-development (recommended) or executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 為票據補「港元金額 / 使用匯率 / 匯率日期」三欄，用 Frankfurter（ECB）公開匯率自動折算，並在「基礎數據」下開一個只讀匯率頁（可手動同步、可一鍵回填歷史票據）。

**Architecture:** 純規則（`ExchangeRateRules`）→ 外部客戶端（`FrankfurterClient`）→ 本地匯率表 `sys_exchange_rates` + 倉儲 → 服務層 `ExchangeRateService`（解析匯率 / 同步 / 回填）→ 掛在 `/api/system` 的端點；`ReceiptService.UpdateAsync` 在保存時呼叫 `ResolveAsync` 寫回三欄。會計收據頁面完全不動。

**Tech Stack:** .NET 10 / C# 14 / EF Core + Npgsql / Minimal API + TypedResults / Vue 3 + Element Plus + axios / `dotnet run` 型 Checks（無測試框架）。

**Spec:** [docs/superpowers/specs/2026-12-12-exchange-rate-hkd-amount-design.md](docs/superpowers/specs/2026-12-12-exchange-rate-hkd-amount-design.md)（實作前先讀第 5、6、7、11 節）

## Global Constraints

- 驗證命令順序固定：`dotnet build backend/MC.Erp.slnx` → `dotnet run --project tests/Accounting.Checks/Accounting.Checks.csproj -c Release`；三個 Checks 共用 Release 輸出，**不可並行**（CS2012）。
- 資料庫**一律不建 FOREIGN KEY**；EF 若產生 FK，同一個 migration 用 raw SQL `ALTER TABLE ... DROP CONSTRAINT` 補掉。
- 不引入 `specs/tech-stack.md` 未列出的依賴；不引入測試框架（Checks 用 `Console` + `throw`）。
- 業務異常一律 `throw new InvalidOperationException(...)`（中文訊息），由 `ExceptionProblemFilter` / `AddExceptionHandler` 轉 ProblemDetails；端點回 `TypedResults`。
- 新端點全部 `RequireAuthorization("admin")`，掛在既有 `/api/system` group（`MapSystemEndpoints` 內呼叫）。
- 表名/端點命名：表 `sys_exchange_rates`，端點 `/api/system/exchange-rates*`，前端 `exchange-rates`。
- 金額精度：`decimal(18,2)`；匯率精度：`decimal(18,8)`；無條件 `decimal.Round(..., MidpointRounding.ToEven)`。
- 提交**必須帶 pathspec**（`git commit -m "..." -- <paths>`）：此倉庫 index 長期有使用者 staged 的變更單據改動，裸 `git commit` 會把他們的檔案掃進來。
- 前端不新增 UI 庫、不引入 emoji 圖標；圖標只放 `frontend/src/assets/icons/*.svg`（Lucide 24×24，`currentColor`）。

## Review Focus

- 票據只有金額沒幣種（或幣種沒金額）時保存必須照舊成功，三欄留 `null`，不能寫 0，也不能因為折算拋錯。
- 外部 API 500 / 超時 / DNS 掛掉時，票據保存仍要 200，`HkdAmount` 留空，匯率表不能被寫入半截資料。
- 同一區間重複同步、或兩次保存同一張票據時，`(CurrencyCode, RateDate)` 唯一索引不能被撞成 500。
- 週末、公眾假期、票據日期在未來的日期：`ExchangeRateDate` 不能晚於票據日，且與票據日相差不超過 7 天。
- 回填（`ExecuteUpdateAsync`）不得改動票據的 `Version` / `UpdatedAt`，否則前端拿著舊版本保存會被樂觀鎖打回 409。

---

### Task 1: 純折算規則 `ExchangeRateRules`

**Files:**
- Create: `backend/Features/System/Services/ExchangeRateRules.cs`
- Test: `tests/Accounting.Checks/Program.cs`（追加在 `Console.WriteLine($"PASS: ...")` 之前）

**Interfaces:**
- Produces:
  - `public static class ExchangeRateRules`（`namespace MC.Erp.Features.System.Services`）
  - `const int MaxStaleDays = 7`
  - `static decimal FromApiRate(decimal foreignPerHkd)` — Frankfurter 回的「1 HKD 兌多少外幣」→ 入庫的「1 外幣兌多少 HKD」
  - `static decimal ToHkd(decimal amount, decimal rateToHkd)`
  - `static bool IsUsable(DateOnly target, DateOnly rateDate)`
  - `static DateOnly HkToday(DateTime utcNow)` / `static DateOnly ResolveDate(DateOnly? receiptDate, DateTime utcNow)`
  - `static bool IsHkd(string? currency)`

- [ ] **Step 1: 先寫檢查（會紅）**

在 `tests/Accounting.Checks/Program.cs` 的 `Console.WriteLine($"PASS: ...")` 前追加（`ExchangeRateRules` 已在 `using MC.Erp.Features.System.Services;` 之下，不需改 using）：

```csharp
// 港元折算純規則
Check(ExchangeRateRules.FromApiRate(0.8529m) == 1.17247040m, "API rate inverted to HKD per unit");
Check(ExchangeRateRules.ToHkd(1000m, 1.17247025m) == 1172.47m, "CNY amount converted to HKD");
Check(ExchangeRateRules.ToHkd(1m, 1.005m) == 1.00m, "Midpoint rounds to even (1.005 -> 1.00)");
Check(ExchangeRateRules.ToHkd(1m, 1.015m) == 1.02m, "Midpoint rounds to even (1.015 -> 1.02)");
Check(ExchangeRateRules.IsUsable(new DateOnly(2026, 12, 12), new DateOnly(2026, 12, 12)), "Same-day rate usable");
Check(ExchangeRateRules.IsUsable(new DateOnly(2026, 12, 12), new DateOnly(2026, 12, 5)), "7 days old still usable");
Check(!ExchangeRateRules.IsUsable(new DateOnly(2026, 12, 12), new DateOnly(2026, 12, 4)), "8 days old is stale");
Check(!ExchangeRateRules.IsUsable(new DateOnly(2026, 12, 12), new DateOnly(2026, 12, 13)), "Future rate rejected");
Check(ExchangeRateRules.ResolveDate(null, new DateTime(2026, 12, 12, 15, 0, 0, DateTimeKind.Utc)) == new DateOnly(2026, 12, 12), "HK date same day before 16:00 UTC");
Check(ExchangeRateRules.ResolveDate(null, new DateTime(2026, 12, 12, 17, 0, 0, DateTimeKind.Utc)) == new DateOnly(2026, 12, 13), "HK date rolls over after 16:00 UTC");
Check(ExchangeRateRules.ResolveDate(new DateOnly(2030, 1, 1), new DateTime(2026, 12, 12, 0, 0, 0, DateTimeKind.Utc)) == new DateOnly(2026, 12, 12),
    "Future receipt date falls back to today");
Check(ExchangeRateRules.IsHkd(" hkd ") && !ExchangeRateRules.IsHkd("cny") && !ExchangeRateRules.IsHkd(null), "HKD detection");
Throws(() => ExchangeRateRules.FromApiRate(0m), "zero API rate rejected");
```

- [ ] **Step 2: 跑檢查，確認紅**

Run: `dotnet run --project tests/Accounting.Checks/Accounting.Checks.csproj -c Release`
Expected: 編譯失敗（`ExchangeRateRules` 不存在）或檢查拋出。

- [ ] **Step 3: 實作**

`FromApiRate`：`foreignPerHkd <= 0` 拋 `InvalidOperationException("匯率必須大於 0")`；回 `decimal.Round(1m / foreignPerHkd, 8, MidpointRounding.ToEven)`。
`ToHkd`：`decimal.Round(amount * rateToHkd, 2, MidpointRounding.ToEven)`。
`IsUsable`：`rateDate <= target && target.DayNumber - rateDate.DayNumber <= MaxStaleDays`。
`HkToday`：`DateOnly.FromDateTime(utcNow.AddHours(8))`。
`ResolveDate`：`receiptDate is { } date && date <= HkToday(utcNow) ? date : HkToday(utcNow)`。
`IsHkd`：`string.Equals(currency?.Trim(), "HKD", StringComparison.OrdinalIgnoreCase)`。

- [ ] **Step 4: 跑檢查，確認綠**

Run: `dotnet run --project tests/Accounting.Checks/Accounting.Checks.csproj -c Release`
Expected: `PASS: <n> accounting checks (no Azure calls)`，n 比之前多 14。

- [ ] **Step 5: 提交**

```bash
git add backend/Features/System/Services/ExchangeRateRules.cs tests/Accounting.Checks/Program.cs
git commit -m "feat(system): add HKD conversion rules" -- backend/Features/System/Services/ExchangeRateRules.cs tests/Accounting.Checks/Program.cs
```

---

### Task 2: `FrankfurterClient` + DI

**Files:**
- Create: `backend/Common/Infrastructure/ExchangeRates/FrankfurterClient.cs`
- Modify: `backend/Program.cs`（`using MC.Erp.Common.Infrastructure.ExchangeRates;` + 在 `PublicHolidayClient` 那段之後註冊）
- Test: `tests/Accounting.Checks/Program.cs`

**Interfaces:**
- Produces:
  - `public sealed record FrankfurterRate(DateOnly Date, string Currency, decimal Rate)`（`Rate` 保持 API 原值）
  - `public sealed class FrankfurterClient(HttpClient http)`
    - `const string BaseAddress = "https://api.frankfurter.dev/"`
    - `Task<IReadOnlyList<FrankfurterRate>> GetDayAsync(IReadOnlyList<string> currencies, DateOnly date, CancellationToken ct = default)`
    - `Task<IReadOnlyList<FrankfurterRate>> GetRangeAsync(IReadOnlyList<string> currencies, DateOnly from, DateOnly to, CancellationToken ct = default)`
    - `static IReadOnlyList<FrankfurterRate> Parse(string json)`
  - DI：`builder.Services.AddHttpClient<FrankfurterClient>(client => { client.BaseAddress = new Uri(FrankfurterClient.BaseAddress); client.Timeout = TimeSpan.FromSeconds(10); });`

- [ ] **Step 1: 先寫檢查（會紅）**

在 Task 1 的檢查之後追加；檔案最尾（top-level statements 之後）加 stub：

```csharp
// Frankfurter（ECB）回應解析
var quotes = FrankfurterClient.Parse("""
[{"date":"2026-12-11","base":"HKD","quote":"CNY","rate":0.91057},
 {"date":"2026-12-11","base":"HKD","quote":"USD","rate":0.12828}]
""");
Check(quotes.Count == 2 && quotes[0].Currency == "CNY" && quotes[0].Date == new DateOnly(2026, 12, 11), "quote rows parsed");
Check(quotes[1].Rate == 0.12828m, "raw API rate kept");
Check(FrankfurterClient.Parse("[]").Count == 0, "empty array parses");
Check(FrankfurterClient.Parse("""
[{"date":"2026-12-11","base":"HKD","quote":"CNY","rate":0}]
""").Count == 0, "non-positive rate dropped");
using (var failing = new HttpClient(new StubHandler(HttpStatusCode.InternalServerError))
    { BaseAddress = new Uri(FrankfurterClient.BaseAddress) })
{
    try
    {
        await new FrankfurterClient(failing).GetDayAsync(["USD"], new DateOnly(2026, 12, 11));
        throw new InvalidOperationException("HTTP 500 must surface as HttpRequestException");
    }
    catch (HttpRequestException) { checks++; }
}
```

檔案最後加（需 `using System.Net;`）：

```csharp
sealed class StubHandler(HttpStatusCode status) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        => Task.FromResult(new HttpResponseMessage(status));
}
```

- [ ] **Step 2: 跑檢查，確認紅**

Run: `dotnet run --project tests/Accounting.Checks/Accounting.Checks.csproj -c Release`
Expected: 編譯失敗（`FrankfurterClient` 不存在）。

- [ ] **Step 3: 實作 client**

`Parse` 用 `JsonSerializer.Deserialize<List<Payload>>(json, JsonSerializerOptions.Web)`，`Payload` 為 `private sealed record Payload(DateOnly Date, string? Quote, decimal Rate)`；過濾 `Quote` 空白或 `Rate <= 0`，`Currency` 取 `Quote.Trim().ToUpperInvariant()`。JSON 不是陣列時讓 `JsonException` 直接冒出（服務層統一吞）。請求路徑：`v2/providers/ecb/rates?base=hkd&quotes={逗號串}&date=yyyy-MM-dd`；區間用 `&from=&to=`。`GetAsync` 內 `response.EnsureSuccessStatusCode()` → `Parse`。

- [ ] **Step 4: 註冊 DI**

`backend/Program.cs`：`using MC.Erp.Common.Infrastructure.ExchangeRates;`；在 `AddHttpClient<PublicHolidayClient>` 之後加 `AddHttpClient<FrankfurterClient>`（BaseAddress + 10s timeout，註解寫「免費公開源沒有 SLA，10 秒就當失敗，不能拖住票據保存」）。

- [ ] **Step 5: 跑檢查，確認綠**

Run: `dotnet run --project tests/Accounting.Checks/Accounting.Checks.csproj -c Release`
Expected: PASS，n 再加 5。

- [ ] **Step 6: 提交**

```bash
git add backend/Common/Infrastructure/ExchangeRates/FrankfurterClient.cs backend/Program.cs tests/Accounting.Checks/Program.cs
git commit -m "feat(system): add Frankfurter ECB rate client" -- backend/Common/Infrastructure/ExchangeRates/FrankfurterClient.cs backend/Program.cs tests/Accounting.Checks/Program.cs
```

---

### Task 3: 匯率表 + 票據三欄 + migration

**Files:**
- Create: `backend/Features/System/Entities/ExchangeRate.cs`
- Modify: `backend/Features/Accounting/Entities/Receipt.cs`（加三欄）
- Modify: `backend/Data/ErpDbContext.cs`（`System` 區加 `DbSet`、`OnModelCreating` 加兩段設定）
- Create: `backend/Migrations/<timestamp>_AddSysExchangeRatesAndReceiptHkd.cs`（`dotnet ef` 產生）

**Interfaces:**
- Produces:
  - `public sealed class ExchangeRate : Entity`（`backend/Common/Domain/Entity.cs` 提供 `Id`；**不**繼承 `AuditableEntity`，此表只追加、不軟刪）
  - 屬性：`string CurrencyCode`、`DateOnly RateDate`、`decimal RateToHkd`、`string Source = "ECB"`、`DateTime FetchedAt`
  - `Receipt` 新欄位：`decimal? HkdAmount`、`decimal? ExchangeRate`、`DateOnly? ExchangeRateDate`
  - `ErpDbContext.ExchangeRates`

- [ ] **Step 1: 建實體 + 改 Receipt**

`ExchangeRate` 只寫屬性，`CurrencyCode = ""`、`Source = "ECB"` 給預設值，`FetchedAt` 由呼叫端給 `DateTime.UtcNow`（與 `Receipt` 的 `UpdatedAt` 慣例一致）。`Receipt` 三欄放在 `CurrencyCode` 之後。

- [ ] **Step 2: 改 `ErpDbContext`**

`// System（系統級字典及其他系統配置）` 區加 `public DbSet<ExchangeRate> ExchangeRates => Set<ExchangeRate>();`。`OnModelCreating` 的 `Receipt` 段加：

```csharp
entity.Property(receipt => receipt.HkdAmount).HasPrecision(18, 2);
entity.Property(receipt => receipt.ExchangeRate).HasPrecision(18, 8);
```

`HolidaySetting` 段之後加：

```csharp
// System 模塊：每日匯率（1 單位外幣兌多少 HKD）；只追加，同一幣種同一日唯一
modelBuilder.Entity<ExchangeRate>(e =>
{
    e.ToTable("sys_exchange_rates");
    e.Property(r => r.CurrencyCode).HasMaxLength(3).IsRequired();
    e.Property(r => r.RateToHkd).HasPrecision(18, 8);
    e.Property(r => r.Source).HasMaxLength(20).IsRequired();
    e.HasIndex(r => new { r.CurrencyCode, r.RateDate }).IsUnique();
});
```

- [ ] **Step 3: 產生 migration**

Run: `dotnet ef migrations add AddSysExchangeRatesAndReceiptHkd --project backend --output-dir Migrations`
Expected: 新增 `backend/Migrations/<timestamp>_AddSysExchangeRatesAndReceiptHkd.cs`，時間戳晚於 `20261211171833`。

- [ ] **Step 4: 檢查 migration 內容（死規定）**

打開新檔：`Up()` 只有 `CreateTable("sys_exchange_rates")`、`CreateIndex(... unique: true)`、`AddColumn` 三欄；**不得出現 `AddForeignKey` / `ForeignKey(`**。若有，同一個 migration 尾端加 `migrationBuilder.Sql("ALTER TABLE ... DROP CONSTRAINT IF EXISTS ...")`。

- [ ] **Step 5: 建置**

Run: `dotnet build backend/MC.Erp.slnx`
Expected: `Build succeeded`，0 error。

- [ ] **Step 6: 提交**

```bash
git add backend/Features/System/Entities/ExchangeRate.cs backend/Features/Accounting/Entities/Receipt.cs backend/Data/ErpDbContext.cs backend/Migrations
git commit -m "feat(system): add sys_exchange_rates table and receipt HKD columns" -- backend/Features/System/Entities/ExchangeRate.cs backend/Features/Accounting/Entities/Receipt.cs backend/Data/ErpDbContext.cs backend/Migrations
```

---

### Task 4: `ExchangeRateRepository`

**Files:**
- Create: `backend/Features/System/Repositories/ExchangeRateRepository.cs`

**Interfaces:**
- Produces（`namespace MC.Erp.Features.System.Repositories`）：
  - `public sealed record ExchangeRateRow(DateOnly Date, string Currency, decimal RateToHkd, string Source, DateTime FetchedAt);`
  - `public sealed record PendingReceipt(Guid Id, decimal Amount, string CurrencyCode, DateOnly? ReceiptDate);`
  - `public sealed class ExchangeRateRepository(ErpDbContext db, IHttpContextAccessor context)`
    - `Task<ExchangeRate?> LatestAsync(string currency, DateOnly onOrBefore)`
    - `Task<List<ExchangeRateRow>> InRangeAsync(DateOnly from, DateOnly to, string? currency)`
    - `Task<HashSet<(string Currency, DateOnly Date)>> ExistingKeysAsync(IReadOnlyCollection<string> currencies, DateOnly from, DateOnly to)`
    - `Task<List<string>> PendingCurrenciesAsync()`
    - `Task<int> InsertManyAsync(IReadOnlyCollection<ExchangeRate> rows)`
    - `Task<int> PendingCountAsync()`
    - `Task<List<PendingReceipt>> PendingReceiptsAsync(DateOnly? from, DateOnly? to)`
    - `Task<int> ApplyConversionAsync(Guid receiptId, decimal hkdAmount, decimal rate, DateOnly rateDate)`
    - `Task<DateTime?> LastFetchedAtAsync()`
  - 慣例：`private CancellationToken Token => context.HttpContext?.RequestAborted ?? default;`（照 `ReceiptRepository`）

- [ ] **Step 1: 實作查詢方法**

`LatestAsync`：`AsNoTracking()`、條件 `CurrencyCode == currency && RateDate <= onOrBefore`、`OrderByDescending(RateDate).FirstOrDefaultAsync(Token)`。
`InRangeAsync`：`RateDate` 在區間、`currency` 有值才篩、`OrderByDescending(Date).ThenBy(Currency)`、投影成 `ExchangeRateRow`。
`ExistingKeysAsync`：同上區間查 `(CurrencyCode, RateDate)`，裝 `HashSet<(string, DateOnly)>`。
`PendingCurrenciesAsync`：`db.Receipts` 條件 `HkdAmount == null && Amount != null && CurrencyCode != null && CurrencyCode != ""`，`Select(CurrencyCode!).Distinct()`。
`PendingCountAsync` / `PendingReceiptsAsync`：同一 predicate；`PendingReceiptsAsync` 再按 `ReceiptDate` 可選篩，`OrderBy(ReceiptDate).ThenBy(Id).Take(20000)`（注釋：單次回填上限 2 萬張，超過請分批指定日期）。
`LastFetchedAtAsync`：`db.ExchangeRates.MaxAsync(r => (DateTime?)r.FetchedAt, Token)`。

- [ ] **Step 2: 實作 `InsertManyAsync`（唯一索引安全）**

```csharp
public async Task<int> InsertManyAsync(IReadOnlyCollection<ExchangeRate> rows)
{
    if (rows.Count == 0) return 0;
    db.ExchangeRates.AddRange(rows);
    try { await db.SaveChangesAsync(Token); return rows.Count; }
    catch (DbUpdateException)
    {
        // 併發同步會撞唯一索引。逐行重試，只 detach 匯率實體：
        // 不能 ChangeTracker.Clear()——同一個 scope 裡 Receipt 還在追蹤，清了就保存不了票據。
        foreach (var row in rows) db.Entry(row).State = EntityState.Detached;
        var inserted = 0;
        foreach (var row in rows)
        {
            if (await db.ExchangeRates.AnyAsync(item => item.CurrencyCode == row.CurrencyCode && item.RateDate == row.RateDate, Token)) continue;
            db.ExchangeRates.Add(row);
            try { await db.SaveChangesAsync(Token); inserted++; }
            catch (DbUpdateException) { db.Entry(row).State = EntityState.Detached; }
        }
        return inserted;
    }
}
```

- [ ] **Step 3: 實作 `ApplyConversionAsync`**

`db.Receipts.Where(r => r.Id == receiptId).ExecuteUpdateAsync(setters => setters.SetProperty(r => r.HkdAmount, hkdAmount).SetProperty(r => r.ExchangeRate, rate).SetProperty(r => r.ExchangeRateDate, rateDate), Token)`。注釋寫明「刻意不改 Version/UpdatedAt：回填不是使用者保存」。

- [ ] **Step 4: 建置 + 跑既有檢查（確認沒弄壞）**

Run: `dotnet build backend/MC.Erp.slnx` → `dotnet run --project tests/Accounting.Checks/Accounting.Checks.csproj -c Release`
Expected: 建置成功；`PASS: ...`（數值不變）。

- [ ] **Step 5: 提交**

```bash
git add backend/Features/System/Repositories/ExchangeRateRepository.cs
git commit -m "feat(system): add exchange rate repository" -- backend/Features/System/Repositories/ExchangeRateRepository.cs
```

---

### Task 5: `ExchangeRateService.ResolveAsync` / `ListAsync` + GET 端點

**Files:**
- Create: `backend/Features/System/Services/ExchangeRateService.cs`
- Create: `backend/Features/System/Endpoints/ExchangeRateEndpoints.cs`
- Modify: `backend/Features/System/Endpoints/SystemEndpoints.cs`（`group.MapExchangeRateEndpoints();`）
- Modify: `backend/Program.cs`（`AddScoped<ExchangeRateRepository>()`、`AddScoped<ExchangeRateService>()`，放 System 模塊區）
- Modify: `backend/Features/System/Endpoints/system.http`

**Interfaces:**
- Produces:
  - `public sealed record ConvertedAmount(decimal Amount, decimal Rate, DateOnly RateDate);`
  - `public sealed record ExchangeRateListResponse(List<ExchangeRateRow> Items, int PendingReceipts, DateTime? LastFetchedAt);`
  - `public sealed class ExchangeRateService(ExchangeRateRepository repo, FrankfurterClient client, ILogger<ExchangeRateService> logger)`
    - `static readonly string[] KnownCurrencies = ["CNY", "USD"]`
    - `Task<ConvertedAmount?> ResolveAsync(decimal? amount, string? currency, DateOnly? receiptDate, CancellationToken ct = default)`
    - `Task<ExchangeRateListResponse> ListAsync(DateOnly? from, DateOnly? to, string? currency, CancellationToken ct = default)`
  - 端點：`GET /api/system/exchange-rates?from&to&currency` → `ExchangeRateListResponse`

- [ ] **Step 1: 實作 `ResolveAsync`**

```csharp
public async Task<ConvertedAmount?> ResolveAsync(decimal? amount, string? currency, DateOnly? receiptDate, CancellationToken ct = default)
{
    if (amount is not { } value || value <= 0) return null;
    var code = currency?.Trim().ToUpperInvariant() ?? "";
    if (code.Length == 0) return null;
    var target = ExchangeRateRules.ResolveDate(receiptDate, DateTime.UtcNow);
    if (ExchangeRateRules.IsHkd(code)) return new ConvertedAmount(value, 1m, target);   // HKD 不查表、不打 API
    var local = await repo.LatestAsync(code, target);
    if (local is not null && ExchangeRateRules.IsUsable(target, local.RateDate))
        return new ConvertedAmount(ExchangeRateRules.ToHkd(value, local.RateToHkd), local.RateToHkd, local.RateDate);
    try
    {
        var fetched = await client.GetDayAsync([code], target, ct);
        var quote = fetched.FirstOrDefault(rate => rate.Currency == code);
        if (quote is null) return null;
        var rate = ExchangeRateRules.FromApiRate(quote.Rate);
        await repo.InsertManyAsync([new ExchangeRate
        {
            CurrencyCode = quote.Currency, RateDate = quote.Date, RateToHkd = rate,
            Source = "ECB", FetchedAt = DateTime.UtcNow
        }]);
        return new ConvertedAmount(ExchangeRateRules.ToHkd(value, rate), rate, quote.Date);
    }
    catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or InvalidOperationException)
    {
        // 匯率拿不到不能擋票據保存：留空待補，之後回填
        logger.LogWarning(exception, "Exchange rate fetch failed for {Currency} on {Date}", code, target);
        return null;
    }
}
```

`ListAsync`：`to ??= ExchangeRateRules.HkToday(DateTime.UtcNow)`、`from ??= to.AddDays(-29)`；`from > to` 拋「開始日期不能晚於結束日期」。回 `new ExchangeRateListResponse(await repo.InRangeAsync(from, to, currency), await repo.PendingCountAsync(), await repo.LastFetchedAtAsync())`。

- [ ] **Step 2: 端點**

`ExchangeRateEndpoints.MapExchangeRateEndpoints(this IEndpointRouteBuilder group)`：`group.MapGet("/exchange-rates", (DateOnly? from, DateOnly? to, string? currency, ExchangeRateService svc, CancellationToken ct) => ...Ok(await svc.ListAsync(from, to, currency, ct))).RequireAuthorization("admin")`。在 `SystemEndpoints.MapSystemEndpoints` 的「假期日曆」之後加 `group.MapExchangeRateEndpoints();`。

- [ ] **Step 3: DI + `.http`**

`Program.cs` System 區加兩行 `AddScoped`。`system.http` 追加：

```http
### 匯率（近 30 天）
GET {{host}}/api/system/exchange-rates
Authorization: Bearer {{token}}
```

（沿用檔內既有變數名，不要新造。）

- [ ] **Step 4: 建置 + 檢查**

Run: `dotnet build backend/MC.Erp.slnx` → `dotnet run --project tests/Accounting.Checks/Accounting.Checks.csproj -c Release`
Expected: 建置成功、`PASS`。

- [ ] **Step 5: 提交**

```bash
git add backend/Features/System/Services/ExchangeRateService.cs backend/Features/System/Endpoints/ExchangeRateEndpoints.cs backend/Features/System/Endpoints/SystemEndpoints.cs backend/Program.cs backend/Features/System/Endpoints/system.http
git commit -m "feat(system): resolve and list exchange rates" -- backend/Features/System/Services/ExchangeRateService.cs backend/Features/System/Endpoints/ExchangeRateEndpoints.cs backend/Features/System/Endpoints/SystemEndpoints.cs backend/Program.cs backend/Features/System/Endpoints/system.http
```

---

### Task 6: 同步（`SyncAsync` + POST 端點）

**Files:**
- Modify: `backend/Features/System/Services/ExchangeRateService.cs`
- Modify: `backend/Features/System/Endpoints/ExchangeRateEndpoints.cs`
- Modify: `backend/Features/System/Endpoints/system.http`

**Interfaces:**
- Produces:
  - `public sealed record SyncExchangeRatesResult(int Stored, int Skipped, int FailedDays);`
  - `Task<SyncExchangeRatesResult> SyncAsync(DateOnly from, DateOnly to, CancellationToken ct = default)`
  - `POST /api/system/exchange-rates/sync`，body `public sealed record SyncExchangeRatesRequest(DateOnly From, DateOnly To)`

- [ ] **Step 1: 實作 `SyncAsync`**

規則：`from > to` 拋錯；`to.DayNumber - from.DayNumber + 1 > 366` 拋「同步區間最多 366 天」。幣種 = `PendingCurrenciesAsync()` 與 `KnownCurrencies` 交集；交集為空則用全部 `KnownCurrencies`。逐幣種 `GetRangeAsync([currency], from, to, ct)`；成功則 `ExistingKeysAsync` 過濾已存在→ `InsertManyAsync`；`stored += 插入數`、`skipped += 略過數`。失敗（`HttpRequestException` / `TaskCanceledException` / `InvalidOperationException`）記 Warning，`failedDays += to.DayNumber - from.DayNumber + 1`，**不拋**。回 `new SyncExchangeRatesResult(stored, skipped, failedDays)`。

- [ ] **Step 2: 端點**

`group.MapPost("/exchange-rates/sync", (SyncExchangeRatesRequest req, ExchangeRateService svc, CancellationToken ct) => ...)` → `Ok(await svc.SyncAsync(req.From, req.To, ct))`，`RequireAuthorization("admin")`。`.http` 加一個 `POST` 例子（`{"from":"2026-11-01","to":"2026-12-12"}`）。

- [ ] **Step 3: 建置 + 檢查**

Run: `dotnet build backend/MC.Erp.slnx` → `dotnet run --project tests/Accounting.Checks/Accounting.Checks.csproj -c Release`
Expected: 建置成功、`PASS`。

- [ ] **Step 4: 提交**

```bash
git add backend/Features/System/Services/ExchangeRateService.cs backend/Features/System/Endpoints/ExchangeRateEndpoints.cs backend/Features/System/Endpoints/system.http
git commit -m "feat(system): sync exchange rates into local table" -- backend/Features/System/Services/ExchangeRateService.cs backend/Features/System/Endpoints/ExchangeRateEndpoints.cs backend/Features/System/Endpoints/system.http
```

---

### Task 7: 票據保存時折算（含投影 / 回應）

**Files:**
- Modify: `backend/Features/Accounting/Services/ReceiptService.cs:27-28`（建構函數）、`:160-162`（保存前折算）
- Modify: `backend/Features/Accounting/Repositories/ReceiptRepository.cs:15-27`（`ReceiptListItem`、`ReceiptDetail`）、`:56-77`（兩個投影）
- Modify: `backend/Features/Accounting/Endpoints/AccountingEndpoints.cs:82-107`（`ReceiptListResponse`、`ReceiptResponse`）
- Test: `tests/Accounting.Checks/Program.cs:136-152`（兩個 position 建構要補參數）

**Interfaces:**
- Consumes: `ExchangeRateService.ResolveAsync(decimal?, string?, DateOnly?, CancellationToken)`、`ConvertedAmount`
- Produces：三個 DTO/投影都多 `decimal? HkdAmount, decimal? ExchangeRate, DateOnly? ExchangeRateDate`（位置固定在 `CurrencyCode` 之後）

- [ ] **Step 1: 注入服務並寫入三欄**

`ReceiptService(ReceiptRepository repo, FileService files, SysDictService dicts, IOcrService ocr, ExchangeRateService rates, ILogger<ReceiptService> logger)`。在 `UpdateAsync` 的 `receipt.CurrencyCode = ...` 之後加：

```csharp
// 金額或幣種沒填就留空（待補），不要寫 0；折算失敗也只是留空
var hkd = await rates.ResolveAsync(receipt.Amount, receipt.CurrencyCode, receipt.ReceiptDate);
receipt.HkdAmount = hkd?.Amount;
receipt.ExchangeRate = hkd?.Rate;
receipt.ExchangeRateDate = hkd?.RateDate;
```

`CreateAsync` 不動（新票據沒有金額）。

- [ ] **Step 2: 投影與回應加三欄**

`ReceiptListItem` / `ReceiptDetail` 的 `CurrencyCode` 後插三欄；`ProjectList` / `ProjectDetail` 對應位置插 `receipt.HkdAmount, receipt.ExchangeRate, receipt.ExchangeRateDate`。`ReceiptListResponse` / `ReceiptResponse` 同位置加三欄，`From(...)` 同步補參數。

- [ ] **Step 3: 修既有 Checks 的 position 建構**

`tests/Accounting.Checks/Program.cs`：`StoredDetail` 的 `ReceiptDetail` 與 `ReceiptListResponse.From(new ReceiptListItem(...))` 兩處，在 `"HKD"` 之後補 `1234.50m, 1m, new DateOnly(2026, 11, 18)`；並加斷言「列表 JSON 帶 hkdAmount」：

```csharp
Check(listedJson.Contains("\"hkdAmount\":1234.50", StringComparison.Ordinal), "List carries HKD amount");
```

- [ ] **Step 4: 建置 + 檢查**

Run: `dotnet build backend/MC.Erp.slnx` → `dotnet run --project tests/Accounting.Checks/Accounting.Checks.csproj -c Release`
Expected: 建置成功、`PASS`。

- [ ] **Step 5: 手動驗收（斷網降級）**

把 `FrankfurterClient` 的 BaseAddress 暫時改成 `https://api.invalid/`，保存一張 CNY 票據：回應必須 200、`hkdAmount` 為 null、日誌有 Warning；驗完改回。

- [ ] **Step 6: 提交**

```bash
git add backend/Features/Accounting/Services/ReceiptService.cs backend/Features/Accounting/Repositories/ReceiptRepository.cs backend/Features/Accounting/Endpoints/AccountingEndpoints.cs tests/Accounting.Checks/Program.cs
git commit -m "feat(accounting): convert receipt amounts to HKD on save" -- backend/Features/Accounting/Services/ReceiptService.cs backend/Features/Accounting/Repositories/ReceiptRepository.cs backend/Features/Accounting/Endpoints/AccountingEndpoints.cs tests/Accounting.Checks/Program.cs
```

---

### Task 8: 回填歷史票據

**Files:**
- Modify: `backend/Features/System/Services/ExchangeRateService.cs`
- Modify: `backend/Features/System/Endpoints/ExchangeRateEndpoints.cs`
- Modify: `backend/Features/System/Endpoints/system.http`
- Test: `tests/Accounting.Checks/IntegrationChecks.cs`（`RunAsync` 內、既有票據檢查之後追加）

**Interfaces:**
- Produces:
  - `public sealed record BackfillHkdResult(int Updated, int StillPending, int Failed);`
  - `Task<BackfillHkdResult> BackfillAsync(DateOnly? from, DateOnly? to, CancellationToken ct = default)`
  - `POST /api/system/exchange-rates/backfill`，body `public sealed record BackfillReceiptHkdRequest(DateOnly? From = null, DateOnly? To = null)`

- [ ] **Step 1: 實作 `BackfillAsync`**

`repo.PendingReceiptsAsync(from, to)` 一次取（上限 2 萬，超過記 Warning）；逐張 `ResolveAsync(receipt.Amount, receipt.CurrencyCode, receipt.ReceiptDate, ct)`：有值 → `ApplyConversionAsync`，`updated++`；null → `failed++`。完成後 `stillPending = await repo.PendingCountAsync()`；Info 記三個數。

- [ ] **Step 2: 端點 + `.http`**

`group.MapPost("/exchange-rates/backfill", (BackfillReceiptHkdRequest req, ExchangeRateService svc, CancellationToken ct) => ...)`，admin；`.http` 加 `POST {{host}}/api/system/exchange-rates/backfill` + `{}`（不帶 from/to = 全量）。

- [ ] **Step 3: 整合檢查（需 DB）**

在 `IntegrationChecks.RunAsync` 內，用 `isolatedConnection` 開 `NpgsqlConnection`：
1. 插一列 `sys_exchange_rates`（`CNY`、`DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1))`、`1.17`、`ECB`、`now()`）。
2. 用 SQL 插一張 `HkdAmount IS NULL` 的 CNY 票據（給 `Id/Version/DocumentTypeDictId/Type/ReceiptDate/Amount/CurrencyCode/OcrStatus/CreatedAt`，兩欄 `Guid.NewGuid()`，`Amount=1000`）。
3. `POST system/exchange-rates/backfill`（`{}`）→ `updated >= 1`。
4. `GET accounting/receipts/{id}` → `hkdAmount == 1170.00`、`exchangeRate == 1.17`、`exchangeRateDate == 該交易日`、`version` 與插入時相同。
5. 再 `POST` 一次 backfill → `updated == 0`（沒有可補的）。

- [ ] **Step 4: 跑整合檢查**

Run: `dotnet run --project tests/Accounting.Checks/Accounting.Checks.csproj -c Release -- --integration`
Expected: 全部 API 檢查通過（需要可用 PostgreSQL；它會自建臨時庫）。

- [ ] **Step 5: 提交**

```bash
git add backend/Features/System/Services/ExchangeRateService.cs backend/Features/System/Endpoints/ExchangeRateEndpoints.cs backend/Features/System/Endpoints/system.http tests/Accounting.Checks/IntegrationChecks.cs
git commit -m "feat(system): backfill receipt HKD amounts" -- backend/Features/System/Services/ExchangeRateService.cs backend/Features/System/Endpoints/ExchangeRateEndpoints.cs backend/Features/System/Endpoints/system.http tests/Accounting.Checks/IntegrationChecks.cs
```

---

### Task 9: 前端匯率頁（頁面 / 路由 / 菜單 / 圖標）

**Files:**
- Modify: `frontend/src/api/system.ts`（檔尾追加類型 + 三個函數）
- Create: `frontend/src/views/system/ExchangeRatesView.vue`
- Create: `frontend/src/assets/icons/banknote.svg`（Lucide `banknote` 原始 path，`fill="none" stroke="currentColor" stroke-width="2"`）
- Modify: `frontend/src/router/index.ts`（`system/basis/settings` 之後）
- Modify: `frontend/src/layouts/MainLayout.vue`（基礎數據 sub-menu 多一項 + `activeMenu` 多一個分支）

**Interfaces:**
- Produces（`api/system.ts`）：

```ts
export interface ExchangeRateRow { date: string; currency: string; rateToHkd: number; source: string; fetchedAt: string }
export interface ExchangeRateListResponse { items: ExchangeRateRow[]; pendingReceipts: number; lastFetchedAt: string | null }
export interface SyncExchangeRatesResult { stored: number; skipped: number; failedDays: number }
export interface BackfillHkdResult { updated: number; stillPending: number; failed: number }

export async function listExchangeRates(params: { from: string; to: string; currency?: string }): Promise<ExchangeRateListResponse>
export async function syncExchangeRates(payload: { from: string; to: string }): Promise<SyncExchangeRatesResult>
export async function backfillReceiptHkd(payload: { from?: string; to?: string }): Promise<BackfillHkdResult>
```

（照檔內既有寫法：`return (await request.get('/system/exchange-rates', { params })) as ExchangeRateListResponse`。）

- [ ] **Step 1: api 函數**

照上面介面追加到 `frontend/src/api/system.ts` 尾端。

- [ ] **Step 2: 頁面**

`ExchangeRatesView.vue`（`<script setup lang="ts">`）：

- `const range = ref<[string, string]>([...])`：默認 `[今天-29, 今天]`，用 `toLocaleDateString` 或 `dayjs`（專案內若無 dayjs 就用 `new Date()` 手算，**不新增依賴**）。
- `const currency = ref('')`（`''` = 全部，選項 `CNY`/`USD`）。
- `const rows = ref<ExchangeRateRow[]>([])`、`pending = ref(0)`、`lastFetchedAt = ref<string | null>(null)`、`loading = ref(false)`、`syncing = ref(false)`、`backfilling = ref(false)`。
- `async function load()` → `listExchangeRates(...)`，填三份狀態。
- `async function refresh()` → 先 `syncExchangeRates({ from, to })`，再 `load()`；成功 `ElMessage.success()`（訊息帶 `stored`）。
- `async function backfill()` → `ElMessageBox.confirm('會補齊所有「有金額但沒港元金額」的票據，確定嗎？')` → `backfillReceiptHkd({})` → `ElMessage.success` + `load()`。
- `onMounted(async () => { await refresh() })`。

模板（Element Plus，沿用 `design-system.md` 的間距與色）：標題列「匯率管理」+ 說明「每天由 Frankfurter（歐洲央行）自動抓取，只讀；票據保存時自動折算港元。」；工具列 `el-date-picker type="daterange"`（`value-format="YYYY-MM-DD"`、`:clearable="false"`、change 觸發 `load`）+ `el-select` 幣種 + `el-button`（`sync` 圖標 `refresh-cw`，「同步區間」）+ `el-button`（icon `banknote`，「回填歷史票據」）；提示行「待補匯率票據 {pending} 張 · 最後同步 {lastFetchedAt}」；`el-table :data="rows"` 五欄（日期 / 幣種 / `1 外幣 = X HKD`（`toFixed(4)`）/ 來源 / 抓取時間），`max-height="560"`，空資料 `el-empty`。

- [ ] **Step 3: 路由 + 菜單**

`router/index.ts` 在 `system/basis/settings` 之後加 `{ path: 'system/basis/exchange-rates', name: 'system-exchange-rates', component: () => import('@/views/system/ExchangeRatesView.vue'), meta: { title: '匯率管理' } }`。
`MainLayout.vue`：`activeMenu` 加 `if (route.path === '/system/basis/exchange-rates') return 'system-exchange-rates'`（放在 `startsWith('/system/')` 之前）；`el-sub-menu index="basis"` 內「假期日曆」之後加 `el-menu-item index="system-exchange-rates"`（`AppIcon name="banknote"`，文字「匯率管理」，`@click="router.push('/system/basis/exchange-rates')"`）。

- [ ] **Step 4: 前端建置**

Run: `pnpm -C frontend run build`
Expected: `vue-tsc` 0 error、`vite build` 成功。

- [ ] **Step 5: 提交**

```bash
git add frontend/src/api/system.ts frontend/src/views/system/ExchangeRatesView.vue frontend/src/assets/icons/banknote.svg frontend/src/router/index.ts frontend/src/layouts/MainLayout.vue
git commit -m "feat(system): add exchange rate page" -- frontend/src/api/system.ts frontend/src/views/system/ExchangeRatesView.vue frontend/src/assets/icons/banknote.svg frontend/src/router/index.ts frontend/src/layouts/MainLayout.vue
```

---

### Task 10: 文檔同步 + 全量驗證

**Files:**
- Modify: `specs/status.md`（入口表加匯率頁與三個端點；模組表 System 模塊補一句）
- Modify: `specs/domain/accounting.md`（折算規則、待補語義、7 天窗、回填行為）
- Modify: `specs/architecture.md`（`sys_exchange_rates`、票據三欄、`Features/System` 目錄樹多 Services/Repositories/Endpoints 檔案）
- Modify: `specs/tech-stack.md`（外部服務：Frankfurter ECB v2，免費無 key，ECB 每日發布）

- [ ] **Step 1: 改四份文檔**

只改與本次相關的段落，條目用繁體中文、與既有表格格式一致；`status.md` 的日期改成 `2026-12-12`。

- [ ] **Step 2: 全量驗證**

Run: `pwsh -File scripts/check.ps1`
Expected: 建置、三個 Checks、前端 build、文檔檢查全綠（連結不失效、`AGENTS.md` 行數合規）。

- [ ] **Step 3: 文檔檢查（若 `check.ps1` 未含）**

Run: `pwsh -File scripts/check-docs.ps1`
Expected: 0 broken link。

- [ ] **Step 4: 提交**

```bash
git add specs/status.md specs/domain/accounting.md specs/architecture.md specs/tech-stack.md
git commit -m "docs: document HKD conversion and exchange rate page" -- specs/status.md specs/domain/accounting.md specs/architecture.md specs/tech-stack.md
```

---

## 完成後自檢（對照 spec 第 12 節）

| 驗收 | 由誰證明 |
|------|----------|
| CNY 1000 / 2026-12-11 → `1172.47` | Task 8 整合檢查（改用該日期與匯率即可複核） |
| HKD 票據 `HkdAmount = Amount`、`ExchangeRate = 1`、不寫匯率表 | Task 7 邏輯 + Task 8 檢查擴充（插一張 HKD 票據，斷言匯率表行數不變） |
| 斷網保存仍 200、`HkdAmount` 空、有 Warning | Task 7 Step 5 手動驗收 |
| 同一票據保存兩次不重複插匯率 | Task 4 `InsertManyAsync` 唯一索引 + Task 8 重跑 backfill 的 `updated == 0` |
| 週末/假日沿用前一交易日、顯示實際交易日 | 匯率頁表格顯示 `rateDate`（API 回實際交易日）；Task 1 `IsUsable` |
| 回填補齊 + 待補張數正確 | Task 8 整合檢查 |
| `check.ps1` 全綠、migration 時間戳 > `20261211171833` | Task 3 Step 4 + Task 10 Step 2 |
| 會計收據頁面零變化 | 未改任何 `views/accounting/*`；`HkdAmount` 三欄只在 API 回應多帶，前端不讀 |

