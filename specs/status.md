# status.md — 當前實現狀態

> specs 其餘文件描述「目標態」，本文件記錄「當前態」。動手前先看這裡，不要把未實現的功能當成已存在。
>
> **專案意志**：本地與生產的行為保持一致，不按 `ASPNETCORE_ENVIRONMENT` 切換功能（API 文檔等）。要新增 `IsDevelopment()` / `IsProduction()` 分支前，必須先向維護者確認。
>
> 最後更新：2026-12-12
---

## 模組狀態

| 模組 | 功能 | 狀態 | 入口 |
|------|------|------|------|
| Identity | 登入、用戶/角色管理、JWT | ✅ 可用 | `Features/Identity` |
| Identity | 角色分配 UI（把角色指派給用戶） | ❌ 未實現（後端 `POST/DELETE /api/identity/users/{userId}/roles/{roleId}` 已就緒，前端沒有入口） | — |
| Identity | `Permission` / `RolePermission` 授權 | ⚠️ 已建模但未接線：token 會帶 `permission` claim，但沒有任何 policy 用到，授權只有 Role-based 的 `admin` | `Program.cs` |
| Attendance | 薪酬表 / 打卡表查詢（薪酬表另可按當月職位快照篩選，**選上級分類連同下級一起算**）、人工維護、按考勤卡重算薪酬 | ✅ 可用 | `AttendanceTableService` / `AttendanceRules` |
| Attendance | 薪酬按「員工 × 職位 × 地盤」分組（一行一個組合），打卡明細帶職位和地盤，可逐日換 | ✅ 可用 | `AttendanceTableService.RecomputePayrollAsync` |
| Attendance | 改打卡明細後自動重算該月薪酬（只有時間 / O.T. / 勞工假 / 職位 / 地盤變動才觸發，只改備註不觸發；跨月時兩個月都重算） | ✅ 可用 | `PUT /api/attendance/punches/{id}` |
| Attendance | 員工（工人）管理：新增、編輯（姓名／工號／職位分類／日薪／在職，職位分類可選）、停用、刪除（軟刪除）；薪酬表與打卡明細的姓名篩選是員工下拉；職位分類在系統字典 `AttendancePosition` 維護，SeedData 只預置「樓面員工」，不回填現有員工 | ✅ 可用（僅 Admin，入口在考勤薪酬頁） | `AttendanceServices` / `DELETE /api/attendance/workers/{id}` |
| Attendance | 地盤：和會計票據共用系統字典 `AccountingSiteCategory`（「系統字典 → 地盤分類」維護，不再有獨立地盤表或 `/attendance/sites` 端點）；地盤可分層（牛房 → 一樓 / 二樓），下拉用樹形結構（`DictTreeSelect`），選中後顯示「牛房 / 一樓」；上級停用時下級一併不可選（歷史資料照舊）；考勤卡同步時從這裡選地盤，停用不出現在下拉，已被打卡明細或票據引用時不能刪除 | ✅ 可用（字典頁，僅 Admin） | `SysDictService` / `POST /api/system/dicts` |
| Attendance | 計薪（工數、MPF、OT、實付人工） | ✅ 由考勤卡同步或改打卡明細時按 `AttendanceRules` 重算「一個員工一個月的一個職位×地盤組合」；勞工假 = 該組打勾的明細數（假日明細由同步時補），未做全月一鍵重算、沒有定時任務 | `AttendanceTableService.RecomputePayrollAsync` |
| Attendance | 批量刪打卡明細（**硬刪除**，一次最多 200 筆，僅 Admin）：刪完立即重算受影響員工該月薪酬；某員工該月一筆不剩時，薪酬表該月的行也一併刪掉（沒有明細就沒有工數） | ✅ 可用 | `POST /api/attendance/punches/batch-delete` |
| Attendance | 外部打卡 API 同步 | ❌ 未實現 | — |
| Attendance | 考勤卡照片掃描（prebuilt-layout → 逐行打卡並落庫，每欄帶置信度；手寫年月姓名不計入複核，可雙擊人工修正；兩步流程：先「標記為已核對」，成功後才出現「同步」，按「同步」導入打卡明細並重算該員工該月薪酬；未核對不能同步，改過內容要重新按「標記為已核對」；同步時按假日日曆補 09:00–17:00 的勞工假明細或打勾） | ✅ 可用（與票據共用 Azure 憑據，需配置才啟用） | `POST /api/attendance/scan`、`GET /api/attendance/scans`、`PUT /api/attendance/scans/{id}`、`POST /api/attendance/scans/{id}/confirm`、`POST /api/attendance/scans/{id}/sync` |
| Accounting | 手動新增票據、上傳/補上原圖（**先裁剪再上傳**，打開即**自動框選票據**、可重試、已存原圖可重裁）、OCR 建議（每欄帶置信度，低於閾值提示人工複核）、刪除票據、ZIP 匯出（分類篩選**列表一律含下級**；提取圖片有「包含下級」開關，默認開；ZIP 文件夾用字典完整路徑） | ✅ 可用（OCR 需配置才啟用） | `ReceiptService` / `ImageCropDialog.vue` |
| VariationOrder | 變更單據：扁平記錄（一組 Before/After = 一條）、地盤必填、事件時間／備註（≤2000）／工數／照片可空；列表（地盤含下級、事件日期）、詳情、新增／編輯／硬刪除；按地盤 + 可選日期匯出，A4 列印／另存 PDF（2 行／頁、滿頁追加簽名頁、工數合計；信頭與簽名區讀共用設定，空值回預設）；菜單與「會計收據」同級，僅 Admin | ✅ 可用（實機列印版式仍以 Chrome／Edge 為準） | `Features/VariationOrder` / `/variation-orders` / `/print/variation-order` |
| Storage | 本地文件上傳 / 下載 / 刪除、MD5、**按 MD5 去重**（同內容共用一個物理文件，最後一筆記錄刪掉時才刪磁盤）；文件類別**只認白名單分組**（`FileService.FileTypeGroups`），類別選項走 `GET /api/storage/types`；篩選可按字典項（**選上級連同下級一起算**）或整個分組（`type=group:<代碼>`）；圖片可**原地壓縮**（`POST /api/storage/files/{id}/compress`，id 不變） | ✅ 可用 | `FileService` / `StorageEndpoints` |
| Storage | 按地盤 / 帳戶的檔案權限（FilePermission） | ❌ 未實現，目前只有 Admin / 非 Admin 粗粒度 | — |
| Storage | 上傳類別的限制 | ✅ 只能落在白名單分組（支出分類／票據類型／地盤分類／考勤卡圖片／變更單據照片／系統文件資產），其他分組一律拒絕；Accounting、AccountingVariationOrder 與 SystemDocumentAsset 分組另需 Admin | `FileService.上传Async` |
| System | 系統字典：分組管理 + 字典項 CRUD，字典值自動編號、可調整排序；**字典項支援上級（`ParentId`）**，同分組內多層（地盤「牛房 → 一樓 / 二樓」），識別碼按層級自動編成 1、1.1、1.1.1，換上級自動重新編號；上級停用時下級一併不可選（`EnsureEnabledAsync`，歷史資料不受影響）；接口不重複返回字典名稱，前端按 id 映射（`dictText()`） | ✅ 可用（字典頁樹形顯示；會計票據、考勤地盤／職位、文件庫類別、字典上級一律用樹形下拉 `DictTreeSelect`） | `SysDictGroupService` / `SysDictService` / `frontend/src/utils/dicts.ts` / `frontend/src/components/DictTreeSelect.vue` |
| System | 假期日曆：`attendance_holidays` + `attendance_holiday_settings`，1823 ical 同步（先抓成功才把舊記錄標成已刪除）、逐年維護、可改日期／名稱、逐天開關、選冬節或聖誕節（選擇持久化）；法定＝勞工假，未開啟的公眾假日不補打卡明細；入口「系統設置 → 基礎數據 → 假期日曆」（僅 Admin） | ✅ 可用 | `HolidayCalendarService` / `HolidayRules` / `POST /api/system/holidays/sync` / `GET,PUT /api/system/holidays/settings` / `frontend/src/views/system/HolidayCalendarView.vue` |
| System | 共用設定：單表 `sys_settings` 8 個 key（公司中英文名、Logo、簽名圖、公司章、VO 上款／簽名區英文名／底部標籤）；`GET /api/system/settings` 回 raw、`GET /api/system/settings/effective` 文字補預設（圖片不補，設定頁與列印頁都用）、`PUT /api/system/settings` 只改有帶的 key；圖片存 `SystemDocumentAsset` 檔案 id，換圖清舊檔；入口「系統設置 → 基礎數據 → 共用設定」（僅 Admin） | ✅ 可用 | `SystemSettingService` / `/system/basis/settings` / `/api/system/settings` |
| System | 匯率管理：單表 `sys_exchange_rates`（1 外幣 = X HKD，唯一索引幣別+日期），Frankfurter（ECB）每日匯率；票據保存時自動折算港元（HKD 直接 1:1，其他幣種先查本地 7 天內、不夠新才打 API，取票據日或之前最近交易日）；`GET /api/system/exchange-rates`（只讀列表，帶待補張數與最後同步時間）、`POST /api/system/exchange-rates/sync`（補指定區間，只補缺不覆蓋）、`POST /api/system/exchange-rates/backfill`（回填有金額但沒港元金額的舊票據，不改 `Version`）；入口「系統設置 → 基礎數據 → 匯率管理」（僅 Admin）。折換失敗不擋票據保存，三欄留空待回填 | ✅ 可用 | `ExchangeRateService` / `ExchangeRateRepository` / `Common/Infrastructure/ExchangeRates/FrankfurterClient` / `frontend/src/views/system/ExchangeRatesView.vue` |
| Accounting | 工作台支出儀表盤：`GET /api/accounting/stats/spending?month=YYYY-MM`（僅 Admin，預設當月）回當月合計／張數／待補匯率張數／上月同口徑合計、12 個月趨勢、分類排行（Top 7 + 其他）、地盤排行（未指定壓最後）、當月逐日合計（補零）；`HkdAmount` 空的票據不計金額但計入待補張數；前端 `DashboardView` 管理員首頁改為儀表盤（月份切換、KPI、趨勢、分類環形、支出日曆、地盤柱狀） | ✅ 可用 | `ReceiptService` / `SpendingMonth` / `/api/accounting/stats/spending` / `frontend/src/views/DashboardView.vue` |
| 前端 | 登入、工作台（管理員：支出儀表盤）、考勤、會計、文件、字典、用戶、假期日曆、共用設定、匯率管理頁 | ✅ 可用 | `frontend/src/views` |

---

## 已知約定不一致（新代碼先別照抄，等統一）

| 項目 | 現況 |
|------|------|
| 命名 | 部分服務用中文方法名（`上傳Async`），部分英文（`ListAsync`），且繁體 / 簡體混用 |
| 種子資料 | `SeedData` 在非 Production 環境會自動建 `admin / Admin@123`（Production 要求 `Bootstrap:AdminPassword`）。**這是 AGENTS.md 金科玉律 7「不按環境分叉」的已知例外**，維護者已確認暫時保留；新代碼不要照抄這個模式 |
| Repository 分層 | Attendance 的打卡明細和薪酬表查詢直接用 `ErpDbContext`（`AttendanceTableService`），只有員工 CRUD 走 `IAttendanceRepository`；Accounting / System 有 Repository，Storage 直接用 DbContext。**不要為了統一而給每個 Service 硬套 Repository** |
| 系統分組 | SeedData 每次啟動會把內建分組的名稱和排序改回程式內建值，用戶對系統分組改名 / 調排序會在下次啟動被蓋掉 |
| 遷移時間戳 | 既有 migration 用的是**本地時間**命名，而 EF 10 的 `migrations add` 產生 **UTC** 時間。下午（本地）新增的 migration 可能排到同日較早建立的 migration **之前**，導致欄位還沒建立就建索引。新增後一定要跑 `dotnet ef migrations list` 確認它排在最後；不在最後就自己改名（id 只是排序用的字串，改檔案名 + `.Designer.cs` 裡的 `[Migration("...")]` 即可） |

---

## 環境與入口

| 項目 | 值 |
|------|-----|
| 後端（Development） | `http://localhost:5209`（`dotnet run`） |
| 前端（Development） | `http://localhost:5173`（`pnpm -C frontend dev`） |
| API 文件 | 所有環境開放 `/scalar` |
| 本地資料庫 | `localhost:5433`，`docker compose up -d postgres` |
| 一鍵驗證 | `pwsh -File scripts/check.ps1` |
| 輸入驗證 | 全域 `AddValidation()`：DataAnnotations 自動生效，失敗回 400 ProblemDetails |
| 錯誤格式 | 統一 ProblemDetails：業務異常由 `ExceptionProblemFilter` 轉 400/403/404/409/500；空 body 的 4xx/5xx 由 `UseStatusCodePages` 補齊 |
| CI | PR 與手動觸發；只做 Release 建置與打包，不跑 Checks；部署僅限默認分支手動觸發 |
