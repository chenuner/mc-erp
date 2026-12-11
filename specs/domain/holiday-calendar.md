# 假期日曆（Holiday Calendar）

> **狀態**：✅ 已採納（2026-12-10 維護者確認）。
> **管什麼**：香港公眾／法定假日的來源、同步、過期、啟用開關，以及考勤卡同步時如何補假日的打卡明細。
> **何時讀**：動「系統設置 → 基礎數據 → 假期日曆」、考勤卡同步、薪酬的勞工假計算時。
> **改到這裡要同步**：`specs/domain/attendance.md`（計薪公式與分組重算那幾條）、`specs/status.md` 的 System / Attendance 條目、`tests/Attendance.Checks`。

---

## 1. 定位

- 入口在**系統設置 → 基礎數據 → 假期日曆**（僅 Admin），不在考勤薪酬頁。
  菜單：`frontend/src/layouts/MainLayout.vue:33-36`（`systemMenus`）加一層 `el-sub-menu`；路由：`frontend/src/router/index.ts:42-53` 加 `/system/basis/holidays`。
- 假日表是**被引用的基礎數據**，不是考勤頁的一部分。考勤模塊只讀它，不寫它。
- 表名沿用拍板的 `attendance_holidays`；代碼放 System 模塊（`Features/System`），因為它管的是基礎數據，不是考勤業務。

## 2. 數據來源

- 1823 的 iCalendar JSON：`https://www.1823.gov.hk/common/ical/tc.json`（HTTP 200 已驗證）。
- **只在管理員按「同步」時抓**。打開頁面、重算薪酬、伺服器啟動、定時任務都不抓。
- 目前返回 2025、2026、2027 三年，每年 17 條。未公布的年份回「官方尚未公布該年假期」。
- 實際結構（與一般 iCal 不同，照原文解析）：

```json
"vevent": [{
  "dtstart": ["20260101", { "value": "DATE" }],
  "dtend":   ["20260102", { "value": "DATE" }],
  "dtstamp": "20250516T064101Z",
  "transp":  "TRANSPARENT",
  "uid":     "20260101@1823.gov.hk",
  "summary": "一月一日"
}]
```

- `dtstart` 是**兩元素陣列**，不是字串；`dtend` 恆為次日，丟棄；`transp` 恆為 `TRANSPARENT`，丟棄。
- **只列非星期日的假期**：2025-04-20（復活節周日）、2027-02-07（農曆年初二，周日）都沒有條目；補假日以「翌日」命名出現在同一份名單。
- 補假日名稱帶「翌日」：2026-04-06 是 `清明節翌日`、2026-04-07 是 `復活節星期一翌日`、2026-05-25 是 `佛誕翌日`、2026-10-19 是 `重陽節翌日`。頁面照原文顯示，不改寫。
- 客戶端：`backend/Common/Infrastructure/Holidays/PublicHolidayClient.cs`，用 `IHttpClientFactory`（named client，超時 15 秒），解析 `vcalendar[0].vevent[]`，回 `(DateOnly Date, string Name, string Uid)` 清單。`uid` 原樣保留。

## 3. 表結構（`attendance_holidays`）

| 欄位 | 型別 | 說明 |
|---|---|---|
| `Id` | uuid PK | |
| `Year` | integer | 由 `dtstart` 推得，方便按年查 |
| `Date` | date | `dtstart` 的日期（香港本地日期） |
| `Name` | varchar(50) | `summary` 原文 |
| `Kind` | varchar(20) | `statutory`（法定）／`public`（公眾但非法定）；手動新增預設 `public` |
| `Enabled` | boolean | 是否算公司給的假（法定預設 true，多出的兩天預設 false） |
| `Source` | varchar(20) | `ical`／`manual` |
| `ExternalUid` | varchar(80) NULL | 1823 的 `uid`，如 `20260101@1823.gov.hk`；手動新增為 null |
| `IsDeleted` / `DeletedAt` | boolean / timestamptz | 繼承 `AuditableEntity`；**過期＝軟刪除**，`DeletedAt` 記過期時間 |
| `CreatedAt` / `UpdatedAt` | timestamptz | 繼承 `AuditableEntity` |

- 實體：`backend/Features/System/Entities/Holiday.cs : AuditableEntity`（基類在 `backend/Common/Domain/AuditableEntity.cs`）。
- 不新增 `ExpiredAt`：專案已有 `IsDeleted` + 全域 `HasQueryFilter` + `WHERE "IsDeleted" = false` 的 filtered unique index（見 `ErpDbContext.cs:65/78/205`），照這套用，過期行在頁面和考勤同步裡自動消失，不用每個查詢手動過濾。
- `ErpDbContext` 配置：`ToTable("attendance_holidays")`；`Name` 50、`Kind` 20、`Source` 20、`ExternalUid` 80；`e.HasQueryFilter(h => !h.IsDeleted)`。
- 唯一索引（只約束未過期的行）：

```csharp
e.HasIndex(h => new { h.Year, h.Date }).IsUnique().HasFilter("\"IsDeleted\" = false");
```

- 不建外鍵（AGENTS 死規定）。資料完整性由 Service 在寫入前查重保證。
- 查詢不用手動過濾；過期行保留在庫裡，頁面不顯示。

### 3.1 年份選擇（`attendance_holiday_settings`）

| 欄位 | 型別 | 說明 |
|---|---|---|
| `Year` | integer PK | `ValueGeneratedNever`，不建 identity |
| `UseWinterSolstice` | boolean | 該年用冬節替代聖誕節 |
| `WinterSolsticeDate` | date NULL | 選冬節時必填 |
| `UpdatedAt` | timestamptz | 最後保存時間 |

- 只記「今年的勞工假用哪個」；不影響已生成的假期行，同步時才用它決定替換哪一天。
- 頁面切換 radio 或選日期時立刻保存，重新打開頁面、切換年份都會回到上次的選擇。
- 同步成功後也寫一次，保持兩邊一致。

## 4. 同步流程

1. 管理員在頁面選年份、選「聖誕節／冬節」；選冬節時必須填日期，系統不猜（冬至日期每年不同，不引入農曆庫）。選擇會存進 `attendance_holiday_settings`。
2. 後端**先抓、先解析成功**（這一步在事務之外，失敗就直接報錯、庫完全不動）。
3. 成功後開一個事務：
   - 該年所有未軟刪除的行設 `IsDeleted = true`、`DeletedAt = now`；
   - 插入解析出的新一批 `Source = ical` 的行（加上冬節那一行，若選了冬節）。
4. 提交，回傳 `{ inserted, expired, warnings, holidays }`。`warnings` 列出：某個法定族在名單裡找不到、2027 農曆年初二按初四補假、冬節日期與年份不符等。

> **順序與原話不同**：原話是「先給舊數據打過期標籤，再拉 ical」。這裡改成「先拉成功才過期」，因為 1823 掛掉或超時時，按原順序會把整年假期清空，考勤同步立刻補錯。效果一樣，風險小一點。

- 被抓取的舊資料（含手動新增的行）一併過期。這是你確認過的行為；若日後要保留手動行，改成只過期 `Source = ical` 即可（本 spec 暫不這樣做）。
- 重複日期：插入前先查該年未過期行，已存在就跳過並計入 `warnings`，不拋 500。

## 5. 分類規則（法定／公眾）

1823 不告訴你哪幾天是法定，只給名稱，所以按**名稱家族**分類，且部分家族按年份才計入法定：

| 家族 | 1823 裡的名稱 | 取法 | 計入法定的年份 |
|---|---|---|---|
| 元旦 | 一月一日 | 直接 | 全部 |
| 農曆年 | 農曆年初一 / 初二 / 初三 / 初四 | 按日期取**前 3 條**（初二落在周日被省略時由初四補上） | 全部 |
| 清明 | 清明節 / 清明節翌日 | 取 1 條 | 全部 |
| 復活節星期一 | 復活節星期一 / 復活節星期一翌日 | 取 1 條 | **2026 起** |
| 耶穌受難節 | 耶穌受難節 / 耶穌受難節翌日 | 各取 1 條 | **2028 / 2030 起** |
| 勞動節 | 勞動節 | 直接 | 全部 |
| 佛誕 | 佛誕 / 佛誕翌日 | 取 1 條 | 全部 |
| 端午 | 端午節 | 直接 | 全部 |
| 回歸 | 香港特別行政區成立紀念日 | 直接 | 全部 |
| 中秋 | 中秋節翌日 | 直接 | 全部 |
| 國慶 | 國慶日 | 直接 | 全部 |
| 重陽 | 重陽節 / 重陽節翌日 | 取 1 條 | 全部 |
| 聖誕 / 冬節 | 聖誕節（或使用者填的冬節） | 二選一 | 全部 |
| 聖誕後 | 聖誕節後第一個周日 | 直接 | 全部 |

- 命中上表的 → `Kind = statutory`、`Enabled = true`；其餘（2025/2026/2027 的耶穌受難節兩天、2025 的復活節星期一）→ `Kind = public`、`Enabled = false`。
- 手動新增的行 `Source = manual`、`Kind = public`、`Enabled` 由表單決定（預設開）；不計入法定天數。冬節是唯一例外：由同步流程建 `Kind = statutory`。
- 純函數放 `backend/Features/System/Services/HolidayRules.cs`（輸入：該年 ical 清單 + 冬節選項；輸出：每條的 `Kind`/`Enabled` + warnings），不碰資料庫，方便 checks。
- 結果天數：**2025 年 14 天、2026 年 15 天、2027 年 15 天**；2028 年 16 天、2030 年 17 天。頁面把「法定天數」顯示出來，和 15 對不上就提醒。
- 選冬節時：`12/25 聖誕節` 改成 `public` + `Enabled = false`，另插入一條 `冬節`（`Kind = statutory`、`Enabled = true`、`Source = manual`、日期用使用者填的）；`12/26 聖誕節後第一個周日` 照舊計入。
- 2026 年實際入庫的 15 條法定：`1/1、2/17、2/18、2/19、4/6 清明節翌日、4/7 復活節星期一翌日、5/1、5/25 佛誕翌日、6/19、7/1、9/26、10/1、10/19 重陽節翌日、12/25、12/26`。
- 「多出來的兩天」在頁面上是兩個開關，預設關；打開就變 17 天。不同客戶要 15 還是 17，不改代碼。

## 6. 考勤卡同步時補假日明細（P3）

`AttendanceCardService.SyncAsync`（`backend/Features/Attendance/Services/AttendanceCardService.cs:330`）在導入完這張卡的打卡明細之後、重算薪酬之前，對該月每個 `Enabled` 的假日（全域 filter 已排除過期行）：

| 這張卡上這天 | 該員工這天已有明細 | 做什麼 |
|---|---|---|
| 有打卡 | — | 只打勾（`IsLaborLeave = true`），時間不動 |
| 沒打卡 | 有（另一張卡或手動錄入） | 不新建，回一條提醒，不卡用戶 |
| 沒打卡 | 沒有 | 新建 09:00–17:00、打勾、`Remark = "法定假日"`，職位和地盤用本次同步的 |

## 7. 薪酬：只補一行，公式不動

- 錢本來就按總工數算（`AttendanceRules.ApplyPayroll`，`AttendanceRules.cs:102-108`）：`總工數 = 工數 + 勞工假`，`實付 = 日薪 × 總工數 − MPF（僱員）+ OT`，MPF 也按總工數。你截圖的 8 + 2 = 10 就是這個公式。
- 現在唯一的缺口：`WorkDaysOf`（`AttendanceRules.cs:79-80`）把打勾的明細排除在工數外，而「勞工假」是薪酬行人工填的。只打勾、沒人填勞工假 → 這天不計錢。原本打勾只是標記（考勤卡沒有假期資訊，見 `ToRecord` 的註解），勞工假由人工在薪酬表補。
- 改成：`RecomputePayrollAsync` 在呼叫 `ApplyPayroll` 前（`AttendanceTableService.cs:160`）加一行：

```csharp
summary.LaborLeaveDays = group.Count(record => record.IsLaborLeave);
```

- `ApplyPayroll`、`WorkDaysOf`、公式、薪酬表欄位都不動。打勾的假日明細 → 勞工假 1 天 → 計入總工數 → 照發，人工不用再填。
- 代價：人工填過的勞工假下次重算會被明細數覆蓋（已確認可接受）。

## 8. 端點（`/api/system/holidays`，全部僅 Admin）

| 方法 | 路徑 | 說明 |
|---|---|---|
| GET | `/api/system/holidays?year=2026` | 未過期的行，按日期排序 |
| GET | `/api/system/holidays/settings?year=2026` | 該年用冬節還是聖誕節；沒有記錄就回預設（聖誕節、null） |
| PUT | `/api/system/holidays/settings` | body `{ year, useWinterSolstice, winterSolsticeDate? }`，upsert |
| POST | `/api/system/holidays/sync` | body `{ year, useWinterSolstice, winterSolsticeDate? }` |
| POST | `/api/system/holidays` | 手動新增 `{ date, name, enabled }` |
| PUT | `/api/system/holidays/{id}` | 改日期／名稱／啟用 |
| DELETE | `/api/system/holidays/{id}` | 軟刪除（`IsDeleted`，不是硬刪） |

- DTO：`HolidayDto(Guid Id, DateOnly Date, string Name, string Kind, bool Enabled, string Source)`；`SyncHolidaysRequest(int Year, bool UseWinterSolstice, DateOnly? WinterSolsticeDate)`；`SaveHolidaySettingsRequest(int Year, bool UseWinterSolstice, DateOnly? WinterSolsticeDate)`；`HolidaySettingsDto(...)`；`HolidayRequest(DateOnly Date, string Name, bool Enabled)`。
- 驗證：`UseWinterSolstice && WinterSolsticeDate is null` → 400；冬節日期的年份必須等於 `Year`。年份不做 2000–2100 之類的防禦性校驗（錯年份只會多一條無用記錄，`1823` 對不上的年份本來就回「尚未公布」）。
- 錯誤一律 `throw` 業務異常（`ExceptionProblemFilter` 轉 400），不 `BadRequest<string>`。
- `system.http` 補至少同步、新增、刪除三個範例。

## 9. 前端

- `frontend/src/views/system/HolidayCalendarView.vue`（新）、`frontend/src/api/system.ts`（加 API）、菜單與路由（見第 1 節）。
- 頁面元素：
  - 年份選擇（預設今年）；「法定 N 天」徽章，和該年應有天數（2025=14、2026–2027=15、2028–2029=16、≥2030=17）對不上就標警示。
  - 「聖誕節／冬節」radio；冬節時顯示日期輸入（必填）。切換或選日期後即時保存，年份切換時載入該年的選擇。
  - 「同步」按鈕（二次確認，文案說明會把該年舊記錄標成過期再寫入）。
  - 表格：日期、星期、名稱、類型（法定／公眾）、啟用開關、來源、操作（編輯／刪除）。
  - 「新增假日」對話框：日期、名稱、啟用。
- 樣式照 `specs/design-system.md` 的既有頁面模式（`page-title`、卡片、表格），不引入新組件庫。

## 10. 測試與驗證

- `tests/Attendance.Checks` 加純函數測試（`HolidayRules` 不碰資料庫）：
  - 2025 = 14 天、2026 = 15 天、2027 = 15 天，逐條日期與名稱核對（含 2026-04-06 `清明節翌日`、2026-04-07 `復活節星期一翌日`）。
  - 2027 農曆年初二落在周日 → 取 2/6、2/8、2/9，並回 warning。
  - 冬節替換：聖誕節變 `public/false`，冬節 `statutory/true`。
  - 2025 的復活節星期一不計入法定；2028/2030 的受難節按年份計入。
- 薪酬：同一批明細（N 筆，其中 M 筆 `IsLaborLeave`）→ `WorkDays = N - M`、`LaborLeaveDays = M`、`TotalWorkDays = N`。
- 假日同步：卡上有打卡 → 只打勾，時間不動；卡上沒打卡且該員工當天無明細 → 新建 09:00–17:00；該員工當天已有明細 → 不新建、回提醒。
- 驗證命令照 `AGENTS.md`：`dotnet build backend/MC.Erp.slnx` → 三個 Checks → `pnpm -C frontend run build` → `pwsh -File scripts/check.ps1`。

## 11. 方案取捨（為什麼不是另外兩種）

| 方案 | 做法 | 為什麼不選 |
|---|---|---|
| A | 重算薪酬時直接讀假日表，`勞工假 = 當月假日數` | 薪酬和假日表綁死；假日表一改，歷史月份跟著變，無法重現 |
| B（採用） | 假日表只影響**同步明細**；薪酬只數明細 | 解耦，明細是唯一計薪來源，改表要重新同步才生效，行為可預期 |
| C | 假日表只做展示，勞工假繼續人工填 | 容易漏填、漏發；和「自動化」的目標相反 |

## 12. 不做（YAGNI）

- 不做定時抓取、不在啟動時自動同步。
- 不引入農曆／天文曆庫算冬至；冬節日期由使用者填。
- 不做過期行的「歷史」列表 UI（留在庫裡即可，日後要再加）。
- 不做按假日明細自動分配到多個地盤（明細落在本次同步的地盤，合計不受影響）。
- 不改考勤頁的入口和佈局；只在同步結果裡加提示。
