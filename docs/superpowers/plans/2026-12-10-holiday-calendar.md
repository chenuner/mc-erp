# 假期日曆 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use subagent-driven-development (recommended) or executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 在「系統設置 → 基礎數據 → 假期日曆」維護每年香港法定假日（1823 同步、可啟停／編輯／過期），考勤卡同步時自動補假日明細，薪酬自動計勞工假。

**Architecture:** System 模塊持有 `attendance_holidays` 表與同步服務；Attendance 模塊只讀它。`AttendanceCardService.SyncAsync` 在導入打卡後補假日明細，`RecomputePayrollAsync` 用明細打勾數覆寫勞工假。1823 只在手動同步時抓，抓成功才在同一事務裡過期舊行並寫入新行。

**Tech Stack:** ASP.NET Core 10 Minimal API + EF Core（PostgreSQL）+ `IHttpClientFactory`；Vue 3 + Element Plus + TypeScript。

**Spec:** `specs/domain/holiday-calendar.md`

## Global Constraints

- 不建外鍵；資料完整性由 Service 寫入前查重（AGENTS 金科玉律 8）。
- 不引入 `specs/tech-stack.md` 未列出的依賴；HTTP 用 `IHttpClientFactory`（已在 tech-stack）。
- 業務異常一律 `throw`，由 `ExceptionProblemFilter` 轉 400；不加 `IsDevelopment()` 分支。
- 表名 `attendance_holidays`；端點全部 `RequireAuthorization("admin")`。
- 新端點補 `.http` 範例；改完照 `AGENTS.md` 的驗證命令跑。

## Review Focus

1. 1823 超時／回空：同步必須「先抓成功才過期」，庫不能先被清空；空結果回 warning，不寫入。
2. 2027 農曆年初二落在周日：取 2/6、2/8、2/9 三天，並回一條 warning。
3. 同月兩張卡都涵蓋同一假日：只補一次，第二張回提醒，不重複計工數。
4. 假日落在月初／月末（1/1、12/31）：09:00–17:00 換成 UTC 後仍屬於該香港月。
5. 薪酬行人工填的勞工假：重算以明細打勾數為準，不報錯、不疊加。

---

### Task 1: 假日表實體 + DbContext + migration

**Files:**
- Create: `backend/Features/System/Entities/Holiday.cs`
- Modify: `backend/Data/ErpDbContext.cs`（`DbSet` 與 `OnModelCreating`）
- Create: `backend/Migrations/<timestamp>_AddAttendanceHolidays.cs`（由 `dotnet ef` 產生）

**Interfaces:**
- Produces: `Holiday : AuditableEntity`（`Year`、`Date`、`Name`、`Kind`、`Enabled`、`Source`、`ExternalUid`）、`enum HolidayKind { Statutory, Public }`、`enum HolidaySource { Ical, Manual }`、`ErpDbContext.Holidays`。

- [ ] **Step 1: 建實體**

`backend/Features/System/Entities/Holiday.cs`：

```csharp
public enum HolidayKind { Statutory, Public }
public enum HolidaySource { Ical, Manual }

public sealed class Holiday : AuditableEntity
{
    public int Year { get; set; }
    public DateOnly Date { get; set; }
    public string Name { get; set; } = "";
    public HolidayKind Kind { get; set; }
    public bool Enabled { get; set; }
    public HolidaySource Source { get; set; }
    public string? ExternalUid { get; set; }
}
```

- [ ] **Step 2: 在 `ErpDbContext` 加 `DbSet` 與映射**

在 `DbSet` 區加 `public DbSet<Holiday> Holidays => Set<Holiday>();`，在 `OnModelCreating` 的 System 區段加：

```csharp
modelBuilder.Entity<Holiday>(e =>
{
    e.ToTable("attendance_holidays");
    e.Property(h => h.Name).HasMaxLength(50);
    e.Property(h => h.Kind).HasConversion<string>().HasMaxLength(20);
    e.Property(h => h.Source).HasConversion<string>().HasMaxLength(20);
    e.Property(h => h.ExternalUid).HasMaxLength(80);
    e.HasQueryFilter(h => !h.IsDeleted);
    e.HasIndex(h => new { h.Year, h.Date }).IsUnique().HasFilter("\"IsDeleted\" = false");
});
```

- [ ] **Step 3: 建 migration 並確認排序**

```bash
cd backend
dotnet ef migrations add AddAttendanceHolidays
dotnet ef migrations list
```

Expected: `AddAttendanceHolidays` 排在列表**最後**。不在最後就照 `specs/status.md:43` 的做法改檔名與 `.Designer.cs` 內的 `[Migration("...")]`。檢查產生的 migration 沒有 FK（有就手動刪掉 `AddForeignKey` 那幾行）。

- [ ] **Step 4: 建置**

Run: `dotnet build backend/MC.Erp.slnx`
Expected: Build succeeded。

- [ ] **Step 5: Commit**

```bash
git add backend/Features/System/Entities/Holiday.cs backend/Data/ErpDbContext.cs backend/Migrations
git commit -m "feat: add attendance holidays table"
```

---

### Task 2: 1823 客戶端 + 分類規則 + 測試

**Files:**
- Create: `backend/Common/Infrastructure/Holidays/PublicHolidayClient.cs`
- Create: `backend/Features/System/Services/HolidayRules.cs`
- Modify: `backend/Program.cs`（註冊 typed client）
- Modify: `tests/Attendance.Checks/Program.cs`（在最後 `Console.WriteLine` 之前加 check）

**Interfaces:**
- Produces: `PublicHolidayClient.GetAsync(CancellationToken ct = default) → Task<IReadOnlyList<PublicHolidayDay>>`；`record PublicHolidayDay(DateOnly Date, string Name, string Uid)`。
- Produces: `HolidayRules.Build(IReadOnlyList<PublicHolidayDay> feed, int year, HolidayChoice choice) → HolidayBuild`；`record HolidayChoice(bool UseWinterSolstice, DateOnly? WinterSolsticeDate)`；`record HolidayBuild(IReadOnlyList<HolidayDraft> Days, IReadOnlyList<string> Warnings)`；`record HolidayDraft(DateOnly Date, string Name, HolidayKind Kind, bool Enabled, HolidaySource Source, string? ExternalUid)`；`HolidayRules.IsStatutory(string name, int year) → bool`。

- [ ] **Step 1: 先寫失敗的測試**

在 `tests/Attendance.Checks/Program.cs` 檔頭加 `using MC.Erp.Common.Infrastructure.Holidays;`、`using MC.Erp.Features.System.Services;`，並在第 376 行 `Console.WriteLine` 之前加：

```csharp
// --- 假期日曆規則 ---
static PublicHolidayDay[] Feed(params (string Date, string Name)[] items) => items
    .Select(item => new PublicHolidayDay(
        DateOnly.ParseExact(item.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture), item.Name, ""))
    .ToArray();

var feed2026 = Feed(
    ("2026-01-01", "一月一日"), ("2026-02-17", "農曆年初一"), ("2026-02-18", "農曆年初二"),
    ("2026-02-19", "農曆年初三"), ("2026-04-03", "耶穌受難節"), ("2026-04-04", "耶穌受難節翌日"),
    ("2026-04-06", "清明節翌日"), ("2026-04-07", "復活節星期一翌日"), ("2026-05-01", "勞動節"),
    ("2026-05-25", "佛誕翌日"), ("2026-06-19", "端午節"), ("2026-07-01", "香港特別行政區成立紀念日"),
    ("2026-09-26", "中秋節翌日"), ("2026-10-01", "國慶日"), ("2026-10-19", "重陽節翌日"),
    ("2026-12-25", "聖誕節"), ("2026-12-26", "聖誕節後第一個周日"));

var built2026 = HolidayRules.Build(feed2026, 2026, new HolidayChoice(false, null));
Check(built2026.Days.Count(day => day.Kind == HolidayKind.Statutory) == 15, "2026 has 15 statutory holidays");
Check(string.Join(",", built2026.Days.Where(day => day.Kind == HolidayKind.Statutory)
        .OrderBy(day => day.Date).Select(day => day.Date.ToString("MM-dd"))) ==
    "01-01,02-17,02-18,02-19,04-06,04-07,05-01,05-25,06-19,07-01,09-26,10-01,10-19,12-25,12-26",
    "2026 statutory dates match the verified list");
Check(built2026.Days.Single(day => day.Date == new DateOnly(2026, 4, 3)).Kind == HolidayKind.Public,
    "Good Friday stays public but not statutory in 2026");
Check(built2026.Days.Single(day => day.Date == new DateOnly(2026, 4, 3)).Enabled == false,
    "The two extra public days start disabled");

// 2027：初二 2/7 是周日不在名單，初四 2/9 補上；非 LNY 日期只需佔位
var feed2027 = Feed(
    ("2027-01-01", "一月一日"), ("2027-02-06", "農曆年初一"), ("2027-02-08", "農曆年初三"),
    ("2027-02-09", "農曆年初四"), ("2027-03-26", "耶穌受難節"), ("2027-03-27", "耶穌受難節翌日"),
    ("2027-03-29", "復活節星期一"), ("2027-04-05", "清明節"), ("2027-05-01", "勞動節"),
    ("2027-05-13", "佛誕"), ("2027-06-09", "端午節"), ("2027-07-01", "香港特別行政區成立紀念日"),
    ("2027-09-16", "中秋節翌日"), ("2027-10-01", "國慶日"), ("2027-10-08", "重陽節"),
    ("2027-12-25", "聖誕節"), ("2027-12-26", "聖誕節後第一個周日"));

var built2027 = HolidayRules.Build(feed2027, 2027, new HolidayChoice(false, null));
Check(built2027.Warnings.Any(warning => warning.Contains("初四")), "2027 warns when 初二 is a Sunday and 初四 fills in");
Check(built2027.Days.Where(day => day.Kind == HolidayKind.Statutory).Count() == 15, "2027 has 15 statutory holidays");

// 2025：復活節星期一 2025 還不是法定
var feed2025 = Feed(
    ("2025-01-01", "一月一日"), ("2025-01-29", "農曆年初一"), ("2025-01-30", "農曆年初二"),
    ("2025-01-31", "農曆年初三"), ("2025-04-04", "清明節"), ("2025-04-18", "耶穌受難節"),
    ("2025-04-19", "耶穌受難節翌日"), ("2025-04-21", "復活節星期一"), ("2025-05-01", "勞動節"),
    ("2025-05-05", "佛誕"), ("2025-05-31", "端午節"), ("2025-07-01", "香港特別行政區成立紀念日"),
    ("2025-10-01", "國慶日"), ("2025-10-06", "中秋節翌日"), ("2025-10-29", "重陽節"),
    ("2025-12-25", "聖誕節"), ("2025-12-26", "聖誕節後第一個周日"));

var built2025 = HolidayRules.Build(feed2025, 2025, new HolidayChoice(false, null));
Check(built2025.Days.Count(day => day.Kind == HolidayKind.Statutory) == 14, "2025 has 14 statutory holidays");
Check(built2025.Days.Single(day => day.Date == new DateOnly(2025, 4, 21)).Kind == HolidayKind.Public,
    "Easter Monday is statutory only from 2026");

// 受難節按年份才計入法定
Check(HolidayRules.IsStatutory("耶穌受難節", 2027) == false && HolidayRules.IsStatutory("耶穌受難節", 2028),
    "Good Friday joins statutory holidays in 2028");
Check(HolidayRules.IsStatutory("耶穌受難節翌日", 2029) == false && HolidayRules.IsStatutory("耶穌受難節翌日", 2030),
    "Good Friday's second day joins in 2030");
Check(HolidayRules.IsStatutory("復活節星期一", 2025) == false && HolidayRules.IsStatutory("復活節星期一", 2026),
    "Easter Monday joins in 2026");

// 空名單 → 零天，同步要在碰資料庫之前就拒絕
Check(HolidayRules.Build([], 2026, new HolidayChoice(false, null)).Days.Count == 0,
    "An empty feed yields no days so sync can refuse before touching the database");

// 冬節替換
var winter = HolidayRules.Build(feed2026, 2026, new HolidayChoice(true, new DateOnly(2026, 12, 22)));
Check(winter.Days.Single(day => day.Date == new DateOnly(2026, 12, 25)) is { Kind: HolidayKind.Public, Enabled: false },
    "Christmas becomes public/disabled when 冬節 is chosen");
Check(winter.Days.Single(day => day.Name == "冬節") is { Kind: HolidayKind.Statutory, Enabled: true },
    "Winter solstice replaces Christmas as the statutory day");
```

- [ ] **Step 2: 跑測試確認失敗**

Run: `dotnet run --project tests/Attendance.Checks/Attendance.Checks.csproj -c Release`
Expected: 編譯失敗（`HolidayRules` / `PublicHolidayDay` 不存在）。

- [ ] **Step 3: 實作 `PublicHolidayClient`**

`backend/Common/Infrastructure/Holidays/PublicHolidayClient.cs`：`public sealed class PublicHolidayClient(HttpClient http)`，`GetAsync` 用 `http.GetStringAsync("ical/tc.json", ct)`，`JsonDocument` 取 `vcalendar[0].vevent[]`，每條讀 `dtstart[0]`（`yyyyMMdd`）、`summary`、`uid`，回 `PublicHolidayDay`。`dtstart` 只取第一個元素，`dtend`／`transp` 忽略。JSON 結構見 spec 第 2 節。

- [ ] **Step 4: 註冊 typed client**

`backend/Program.cs` 的 service 註冊區加：

```csharp
builder.Services.AddHttpClient<PublicHolidayClient>(client =>
{
    client.BaseAddress = new Uri("https://www.1823.gov.hk/common/");
    client.Timeout = TimeSpan.FromSeconds(15);
});
```

- [ ] **Step 5: 實作 `HolidayRules`**

`backend/Features/System/Services/HolidayRules.cs`（純函數，不碰資料庫）：

- `IsStatutory(name, year)`：名稱屬 spec 第 5 節的家族就算；`復活節星期一*` 要 `year >= 2026`；`耶穌受難節` 要 `year >= 2028`、`耶穌受難節翌日` 要 `year >= 2030`。
- `Build`：只取 `Date.Year == year` 的條目；命中法定家族 → `Kind = Statutory`、`Enabled = true`，其餘 → `Public`、`Enabled = false`。
- 農曆年：按日期排序取前三條；若缺「初二」（周日）就用「初四」補，並加 warning `"{year} 農曆年初二落在周日，已按初四（{date:MM-dd}）補足三天，請確認"`。
- 其他家族：先找原名，沒有就用「翌日」版本；一個都找不到就加 warning `"找不到 {family}"`。
- 選冬節：把 `聖誕節` 改成 `Public` + `Enabled = false`，另加 `冬節`（`Statutory`、`Enabled = true`、`Source = Manual`、`ExternalUid = null`、日期用傳入值）。
- 回傳 `HolidayBuild(Days, Warnings)`，`Days` 按日期排序。

- [ ] **Step 6: 跑測試確認通過**

Run: `dotnet run --project tests/Attendance.Checks/Attendance.Checks.csproj -c Release`
Expected: `PASS: <N> attendance checks (no Azure calls)`。

- [ ] **Step 7: Commit**

```bash
git add backend/Common/Infrastructure/Holidays backend/Features/System/Services/HolidayRules.cs backend/Program.cs tests/Attendance.Checks/Program.cs
git commit -m "feat: fetch and classify Hong Kong public holidays"
```

---

### Task 3: 同步服務 + 端點 + `.http`

**Files:**
- Create: `backend/Features/System/Services/HolidayCalendarService.cs`
- Create: `backend/Features/System/Endpoints/HolidayEndpoints.cs`
- Modify: `backend/Features/System/Endpoints/SystemEndpoints.cs`（在 `MapSystemEndpoints` 內呼叫）
- Modify: `backend/Program.cs`（`AddScoped<HolidayCalendarService>()`）
- Modify: `backend/Features/System/system.http`

**Interfaces:**
- Consumes: Task 1 的 `Holiday`、Task 2 的 `PublicHolidayClient` 與 `HolidayRules.Build`。
- Produces: `HolidayCalendarService` 的 `ListAsync(int year, CancellationToken)`、`SyncAsync(int year, bool useWinterSolstice, DateOnly? winterSolsticeDate, CancellationToken)`、`CreateAsync(DateOnly date, string name, bool enabled, CancellationToken)`、`UpdateAsync(Guid id, DateOnly date, string name, bool enabled, CancellationToken)`、`DeleteAsync(Guid id, CancellationToken)`；`record SyncHolidayOutcome(int Inserted, int Expired, IReadOnlyList<string> Warnings)`。

- [ ] **Step 1: 實作 `HolidayCalendarService`**

建構子注入 `ErpDbContext db`、`PublicHolidayClient client`、`ILogger<HolidayCalendarService> logger`。

- `ListAsync`：`db.Holidays.Where(h => h.Year == year).OrderBy(h => h.Date).ToListAsync`（全域 filter 已排除過期行）。
- `SyncAsync`：
  1. 驗證 `year` 2000–2100；`useWinterSolstice` 但沒日期 → `throw new InvalidOperationException("選了冬節就要填日期")`；冬節日期年份 ≠ year → throw。
  2. `var feed = await client.GetAsync(ct);` —— **抓取在事務之前**，失敗直接拋，庫不動。
  3. `HolidayRules.Build(feed.Where(x => x.Date.Year == year).ToList(), year, new(...))`；`Days.Count == 0` → throw `"1823 尚未公布該年假期"`。
  4. `await using var tx = await db.Database.BeginTransactionAsync(ct);`
  5. 該年未過期的行全部 `IsDeleted = true; DeletedAt = DateTime.UtcNow;`。
  6. 逐條插入；用 `HashSet<DateOnly>` 擋同批重複，重複的加 warning。
  7. `SaveChangesAsync` → `CommitAsync`。
  8. 回 `SyncHolidayOutcome(Inserted, Expired, Warnings)`。
- `CreateAsync`：`Date.Year` 寫進 `Year`；先查同 `Year + Date` 未過期行，有就 throw `"這天已經有假期記錄"`；`Kind = Public`、`Source = Manual`。
- `UpdateAsync`：找不到回 `null`；改 `Date` 時同步改 `Year`，先查重；`Kind`/`Source` 不變。
- `DeleteAsync`：`IsDeleted = true; DeletedAt = DateTime.UtcNow;`，找不到回 `false`。

- [ ] **Step 2: 實作端點**

`backend/Features/System/Endpoints/HolidayEndpoints.cs`，`public static void MapHolidayEndpoints(this RouteGroupBuilder group)`：

```csharp
group.MapGet("/holidays", ...).RequireAuthorization("admin");
group.MapPost("/holidays/sync", ...).RequireAuthorization("admin");
group.MapPost("/holidays", ...).RequireAuthorization("admin");
group.MapPut("/holidays/{id:guid}", ...).RequireAuthorization("admin");
group.MapDelete("/holidays/{id:guid}", ...).RequireAuthorization("admin");
```

DTO（照 `SystemEndpoints.cs` 的 `sealed record` 風格，`AddValidation` 已全域）：

```csharp
public sealed record HolidayDto(Guid Id, DateOnly Date, string Name, string Kind, bool Enabled, string Source);
public sealed record SyncHolidaysRequest(int Year, bool UseWinterSolstice, DateOnly? WinterSolsticeDate);
public sealed record HolidayRequest([Required] DateOnly Date, [Required, MaxLength(50)] string Name, bool Enabled = true);
public sealed record SyncHolidaysResult(int Inserted, int Expired, IReadOnlyList<string> Warnings, IReadOnlyList<HolidayDto> Holidays);
```

`ToDto`：`Kind = h.Kind == HolidayKind.Statutory ? "statutory" : "public"`，`Source = h.Source == HolidaySource.Ical ? "ical" : "manual"`。`SyncAsync` 回傳後用 `ListAsync` 取最新清單放進結果。

在 `SystemEndpoints.MapSystemEndpoints` 的 `group` 建立後加 `group.MapHolidayEndpoints();`。

- [ ] **Step 3: 註冊服務**

`backend/Program.cs` 的 `SysDictService` 註冊旁加 `builder.Services.AddScoped<HolidayCalendarService>();`。

- [ ] **Step 4: 補 `.http`**

`backend/Features/System/system.http` 加：

```http
### 取某年假期
GET {{host}}/api/system/holidays?year=2026
Authorization: Bearer {{token}}

### 從 1823 同步（會把該年舊記錄標成過期）
POST {{host}}/api/system/holidays/sync
Authorization: Bearer {{token}}
Content-Type: application/json

{ "year": 2026, "useWinterSolstice": false }

### 手動新增
POST {{host}}/api/system/holidays
Authorization: Bearer {{token}}
Content-Type: application/json

{ "date": "2026-12-22", "name": "冬節", "enabled": true }

### 刪除（軟刪除）
DELETE {{host}}/api/system/holidays/00000000-0000-0000-0000-000000000000
Authorization: Bearer {{token}}
```

- [ ] **Step 5: 建置**

Run: `dotnet build backend/MC.Erp.slnx`
Expected: Build succeeded。

- [ ] **Step 6: Commit**

```bash
git add backend/Features/System backend/Program.cs
git commit -m "feat: add holiday calendar endpoints and sync service"
```

---

### Task 4: 考勤卡同步補明細 + 薪酬一行

**Files:**
- Modify: `backend/Features/Attendance/Services/AttendanceRules.cs`（加兩個純函數）
- Modify: `backend/Features/Attendance/Services/AttendanceCardService.cs:391-394`（`SaveChanges` 之後、重算之前）
- Modify: `backend/Features/Attendance/Services/AttendanceTableService.cs:160`（`ApplyPayroll` 之前一行）
- Modify: `tests/Attendance.Checks/Program.cs`

**Interfaces:**
- Consumes: Task 1 的 `Holiday`（`db.Holidays`）、`AttendanceRules.MonthRange`。
- Produces: `AttendanceRules.HolidayRecord(int year, int month, int day, Guid workerId, Guid siteDictId, Guid? positionDictId, Guid sourceScanId) → AttendanceRecord`；`AttendanceRules.ShouldCreateHolidayRecord(bool thisCardHasPunch, bool workerAlreadyHasRecord) → bool`。

- [ ] **Step 1: 先寫失敗的測試**

在 Task 2 的 check 之後加：

```csharp
// --- 假日明細與薪酬 ---
var holidayRecord = AttendanceRules.HolidayRecord(2026, 5, 25, Guid.NewGuid(), Guid.NewGuid(), null, Guid.NewGuid());
Check(holidayRecord.ClockInTime == new DateTime(2026, 5, 25, 1, 0, 0, DateTimeKind.Utc),
    "09:00 Hong Kong is 01:00 UTC");
Check(holidayRecord.ClockOutTime == new DateTime(2026, 5, 25, 9, 0, 0, DateTimeKind.Utc),
    "17:00 Hong Kong is 09:00 UTC");
Check(holidayRecord.IsLaborLeave && holidayRecord.Remark == "法定假日", "The supplement is an enabled labour-leave day");
Check(!AttendanceRules.ShouldCreateHolidayRecord(true, false) &&
      !AttendanceRules.ShouldCreateHolidayRecord(false, true) &&
      AttendanceRules.ShouldCreateHolidayRecord(false, false),
    "Create only when this card has no punch and the worker has no record that day");

var holidayBatch = new List<AttendanceRecord>
{
    new() { ClockInTime = new DateTime(2026, 5, 25, 1, 0, 0, DateTimeKind.Utc), IsLaborLeave = true },
    new() { ClockInTime = new DateTime(2026, 5, 26, 1, 0, 0, DateTimeKind.Utc) },
    new() { ClockInTime = new DateTime(2026, 5, 27, 1, 0, 0, DateTimeKind.Utc) },
};
var holidaySummary = new MonthlyWorkSummary();
holidaySummary.LaborLeaveDays = holidayBatch.Count(record => record.IsLaborLeave);
AttendanceRules.ApplyPayroll(holidaySummary, 900m, AttendanceRules.WorkDaysOf(holidayBatch), 0m);
Check(holidaySummary is { WorkDays: 2m, LaborLeaveDays: 1m, TotalWorkDays: 3m },
    "A ticked holiday adds one labour-leave day and one total work day");

// 月初的假日換成 UTC 後仍留在同一個香港月
var newYear = AttendanceRules.HolidayRecord(2026, 1, 1, Guid.NewGuid(), Guid.NewGuid(), null, Guid.NewGuid());
var (janStart, janEnd) = AttendanceRules.MonthRange(2026, 1);
Check(newYear.ClockInTime >= janStart && newYear.ClockInTime < janEnd,
    "A 1 January holiday stays inside the January Hong Kong month");
```

- [ ] **Step 2: 跑測試確認失敗**

Run: `dotnet run --project tests/Attendance.Checks/Attendance.Checks.csproj -c Release`
Expected: 編譯失敗（`HolidayRecord` / `ShouldCreateHolidayRecord` 不存在）。

- [ ] **Step 3: 加兩個純函數**

`AttendanceRules`：

```csharp
public const string HolidayRemark = "法定假日";

public static AttendanceRecord HolidayRecord(int year, int month, int day, Guid workerId, Guid siteDictId,
    Guid? positionDictId, Guid sourceScanId) => new()
{
    WorkerId = workerId,
    SiteDictId = siteDictId,
    PositionDictId = positionDictId,
    ClockInTime = HongKong(year, month, day, new TimeOnly(9, 0)),
    ClockOutTime = HongKong(year, month, day, new TimeOnly(17, 0)),
    IsLaborLeave = true,
    Remark = HolidayRemark,
    SourceScanId = sourceScanId,
};

public static bool ShouldCreateHolidayRecord(bool thisCardHasPunch, bool workerAlreadyHasRecord) =>
    !thisCardHasPunch && !workerAlreadyHasRecord;
```

- [ ] **Step 4: `AttendanceCardService.SyncAsync` 補明細**

在 `await db.SaveChangesAsync(ct);`（目前第 391 行）之後、`tables.RecomputePayrollAsync` 之前：

```csharp
var monthHolidays = await db.Holidays
    .Where(holiday => holiday.Year == year && holiday.Enabled)
    .ToListAsync(ct);
var supplements = new List<AttendanceRecord>();
foreach (var holiday in monthHolidays.Where(holiday => holiday.Date.Month == month))
{
    var day = holiday.Date.Day;
    var thisCardRecord = records.FirstOrDefault(record => record.ClockInTime.AddHours(8).Day == day);
    if (thisCardRecord is not null)
    {
        thisCardRecord.IsLaborLeave = true;
        continue;
    }
    var workerHasRecord = await db.AttendanceRecords.AnyAsync(record =>
        record.WorkerId == worker.Id && record.ClockInTime >= start && record.ClockInTime < end &&
        record.ClockInTime.AddHours(8).Day == day, ct);
    if (!AttendanceRules.ShouldCreateHolidayRecord(false, workerHasRecord))
    {
        warnings.Add($"第 {day} 日（{holiday.Name}）已經有打卡明細，沒有再補。");
        continue;
    }
    supplements.Add(AttendanceRules.HolidayRecord(year, month, day, worker.Id, site.Id, worker.PositionDictId, scan.Id));
}
db.AttendanceRecords.AddRange(supplements);
await db.SaveChangesAsync(ct);
```

`warnings` 是方法內已有的 `List<string>`，最後一起進 `CardSyncResult`。

- [ ] **Step 5: 薪酬加一行**

`AttendanceTableService.RecomputePayrollAsync` 在 `AttendanceRules.ApplyPayroll(...)`（第 160 行）之前加：

```csharp
summary.LaborLeaveDays = group.Count(record => record.IsLaborLeave);
```

同時把方法註解第 106 行「勞工假不在考勤卡上，沿用該行原有的值」改成「勞工假 = 該組打勾的明細數」。

- [ ] **Step 6: 跑測試確認通過**

Run: `dotnet run --project tests/Attendance.Checks/Attendance.Checks.csproj -c Release`
Expected: `PASS: <N> attendance checks (no Azure calls)`。

- [ ] **Step 7: 建置 + Commit**

Run: `dotnet build backend/MC.Erp.slnx`

```bash
git add backend/Features/Attendance tests/Attendance.Checks/Program.cs
git commit -m "feat: add holiday punch records and derive labour leave from them"
```

---

### Task 5: 前端頁面 + 菜單 + 路由

**Files:**
- Modify: `frontend/src/api/system.ts`
- Create: `frontend/src/views/system/HolidayCalendarView.vue`
- Modify: `frontend/src/router/index.ts:42-53`
- Modify: `frontend/src/layouts/MainLayout.vue:69-78`

**Interfaces:**
- Consumes: Task 3 的 `/api/system/holidays` 五個端點。
- Produces: `listHolidays(year)`、`syncHolidays(payload)`、`createHoliday(payload)`、`updateHoliday(id, payload)`、`deleteHoliday(id)`，型別 `HolidayDto`、`SyncHolidaysResult`。

- [ ] **Step 1: 加 API 客戶端**

`frontend/src/api/system.ts` 加：

```ts
export interface HolidayDto {
  id: string
  date: string
  name: string
  kind: 'statutory' | 'public'
  enabled: boolean
  source: 'ical' | 'manual'
}

export interface SyncHolidaysRequest {
  year: number
  useWinterSolstice: boolean
  winterSolsticeDate?: string | null
}

export interface SyncHolidaysResult {
  inserted: number
  expired: number
  warnings: string[]
  holidays: HolidayDto[]
}

export interface HolidayRequest {
  date: string
  name: string
  enabled?: boolean
}
```

函數照同檔既有風格（`request.get/post/put/delete` + `as`）。同步用 `request.post('/system/holidays/sync', payload)`。

- [ ] **Step 2: 建頁面**

`frontend/src/views/system/HolidayCalendarView.vue`，照 `frontend/src/views/system/CategoriesView.vue` 的頁面骨架（`page-title`、卡片、`el-table`）：

- 年份 `el-select`（今年往前 1 年、往後 5 年），預設今年；切換即 `listHolidays(year)`。
- 徽章：`法定 N 天`，與 `expectedStatutory(year)` 比對（2025=14、2026–2027=15、2028–2029=16、≥2030=17），不符時顯示 warning 色。
- `el-radio-group` 選「聖誕節／冬節」；選冬節時出 `el-date-picker`（必填，年份必須等於當前年份）。
- 「同步」按鈕：`ElMessageBox.confirm` 說明「會把該年舊記錄標成過期，再從 1823 寫入新記錄」，成功後提示 `inserted/expired` 並把 `warnings` 逐條顯示，再刷新列表。
- `el-table` 欄位：日期、星期、名稱、類型（法定／公眾）、啟用（`el-switch`，改動即 `updateHoliday`）、來源、操作（編輯／刪除）。
- 「新增假日」對話框：日期、名稱、啟用（預設開）。
- 錯誤交給現有 axios 攔截器；不要自己吞掉。

- [ ] **Step 3: 路由 + 菜單**

`frontend/src/router/index.ts` 在 `system/users` 路由後加：

```ts
{
  path: 'system/basis/holidays',
  name: 'system-holidays',
  component: () => import('@/views/system/HolidayCalendarView.vue'),
  meta: { title: '假期日曆' },
},
```

`frontend/src/layouts/MainLayout.vue` 在 `systemMenus` 的 `el-menu-item` 之後、`</el-sub-menu>` 之前加：

```html
<el-sub-menu index="basis">
  <template #title>
    <AppIcon name="database" :size="18" />
    <span>基礎數據</span>
  </template>
  <el-menu-item index="system-holidays" @click="router.push('/system/basis/holidays')">
    <AppIcon name="calendar-days" :size="18" />
    <template #title>假期日曆</template>
  </el-menu-item>
</el-sub-menu>
```

- [ ] **Step 4: 型別檢查 + 建置**

Run: `pnpm -C frontend run build`
Expected: 建置成功，無 TS 錯誤。

- [ ] **Step 5: Commit**

```bash
git add frontend/src/api/system.ts frontend/src/views/system/HolidayCalendarView.vue frontend/src/router/index.ts frontend/src/layouts/MainLayout.vue
git commit -m "feat: add holiday calendar page"
```

---

### Task 6: 文檔同步 + 全量驗證

**Files:**
- Modify: `specs/status.md`
- Modify: `specs/architecture.md`
- Modify: `specs/domain/attendance.md`

- [ ] **Step 1: 更新 `specs/status.md`**

System 條目加「假期日曆」：入口頁 `/system/basis/holidays`、端點 `/api/system/holidays`、狀態「已完成」；Attendance 條目把「勞工假人工填」改成「勞工假由同步明細自動計算」。

- [ ] **Step 2: 更新 `specs/architecture.md`**

目錄樹加 `Features/System/Entities/Holiday.cs`、`Services/HolidayRules.cs`、`Services/HolidayCalendarService.cs`、`Endpoints/HolidayEndpoints.cs`、`Common/Infrastructure/Holidays/PublicHolidayClient.cs`；「數據庫」加 `attendance_holidays` 表與唯一索引。

- [ ] **Step 3: 更新 `specs/domain/attendance.md`**

在計薪公式那幾條旁加一句：「勞工假 = 該月明細中 `IsLaborLeave = true` 的筆數，由 `RecomputePayrollAsync` 自動寫入；補假日明細的規則見 `holiday-calendar.md` 第 6 節。」

- [ ] **Step 4: 一鍵驗證**

Run: `pwsh -File scripts/check.ps1`
Expected: 後端建置、三個 Checks、前端建置、文檔檢查全部 PASS。把輸出貼在 PR。

- [ ] **Step 5: Commit**

```bash
git add specs
git commit -m "docs: record holiday calendar feature"
```
