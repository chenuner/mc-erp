# 變更單據（Variation Order）設計

日期：2026-12-11
狀態：已批准（2026-12-11）
修訂：2026-12-11 按審批改為獨立後端模組、Remark 2000、取消匯出上限、移除多餘校驗。
範圍：新增「變更單據」功能。前端菜單與「會計收據」**同級（兄弟，不是子菜單）**；後端獨立 `Features/VariationOrder` 與 `/api/variation-orders`，與菜單同級。含 CRUD、圖片上傳、A4 列印／另存 PDF。

## 1. 目標與決策

把工地「變更前 / 變更後」照片、備註、事件時間、地盤整理成記錄；按地盤 + 可選日期範圍匯出成一份 A4 PDF，版式對齊 `D:\Menu\铭成\HKU-VO-01(1).pdf`：公司信頭、To/Attn/Ref/Date/Project、`# | Before | After | Remark`、工數合計、簽名區、頁碼。

| 題目 | 決策 |
|------|------|
| 單據結構 | 扁平記錄；一組 Before/After = 一條記錄；匯出時合併成多行 |
| PDF | 瀏覽器列印／另存 PDF；不引入 PDF 庫 |
| 事件原因 | 不設獨立欄位，寫在 `Remark` |
| 地盤 | `SiteCategoryDictId` 必填 |
| 事件時間 | `EventAt` 可空；`BeforeAt` / `AfterAt` 預留，本版 UI 不顯示 |
| 備註 | `Remark` 可空，最多 2000 字 |
| 圖片 | Before/After 各自可空，也可兩張都沒有；不設「至少一張」 |
| 工數 | `LaborDays` 可空；後端不設範圍（前端 `min=0`），PDF 顯示「所需 N 工」，末頁合計 |
| 權限 | 只有 Admin（菜單 + API） |
| 匯出表頭 | To/Attn/Ref/Date/Project 在對話框填，均可空；Ref 預設 `HKU-VO-{yyyyMMdd}`、Date 今天、Project 地盤路徑 |
| 簽名／公司章 | 本版留空白；未來在「基礎數據」配置 |

**非目標**：後端 PDF、審批／狀態、圖片裁剪／旋轉／OCR、Before/After 各自時間 UI、多個地盤一份 PDF、信頭／簽名設置頁、新依賴（QuestPDF / iText / pdf-lib / jsPDF / html2canvas 等）。

## 2. 用戶流程

### 2.1 新增

1. 菜單「會計收據」下方（同級）點「變更單據」→「新增變更單據」。
2. 選地盤（必填）。
3. 選事件時間（可空，預設現在）。
4. 上傳 Before / After（各自可空）。
5. 填備註（可空，≤2000 字）、工數（可空）。
6. 儲存；只有地盤必填。

### 2.2 列表／維護

- 按事件時間倒序（null 最後）；按地盤（含下級）、事件日期範圍篩選。
- 列：序號、地盤、事件時間（空顯示「—」）、Before/After 縮圖、備註、工數、操作。
- 詳情看大圖；編輯；刪除（硬刪除，二次確認）；分頁預設 20。

### 2.3 匯出

1. 列表點「導出 PDF」；對話框自動帶入列表目前的地盤與日期範圍。
2. 填地盤（必填）、日期範圍（可空）、To/Attn/Ref/Date/Project（均可空，有默認）。
3. 前端先查筆數：0 → 提示沒有資料；不設筆數上限。
4. 點「生成 PDF」：同步開新分頁 → 查筆數 → 通過後導向列印頁；失敗關閉分頁。
5. 列印頁按「列印 / 另存為 PDF」，瀏覽器選 A4、關閉頁眉頁腳。

## 3. 資料模型

### 3.1 `VariationOrder`

位置 `backend/Features/VariationOrder/Entities/VariationOrder.cs`，繼承 `AuditableEntity`。

| 欄位 | 型別 | 必填 | 說明 |
|------|------|------|------|
| `Id` | `Guid` | 是 | PK |
| `SiteCategoryDictId` | `Guid` | 是 | `AccountingSiteCategory` |
| `SiteCategoryDict` | `SysDict?` | 否 | 導航 |
| `EventAt` | `DateTime?` | 否 | UTC；可空 |
| `BeforeAt` / `AfterAt` | `DateTime?` | 否 | 預留，UTC；本版不用 |
| `BeforePhotoId` / `AfterPhotoId` | `Guid?` | 否 | `FileItem`，可空 |
| `BeforePhoto` / `AfterPhoto` | `FileItem?` | 否 | 導航 |
| `Remark` | `string?` | 否 | ≤2000 字；空白存 null |
| `LaborDays` | `int?` | 否 | 可空；後端不設範圍 |
| `Version` | `Guid` | 是 | 併發 token |

約束：

- 每個非空照片 id 必須存在、類別 `AccountingVariationOrder`、未被其他 VO 使用（`AnyAsync`，排除自己）。
- Before/After 可同時 null；`Remark` / `EventAt` 可 null；不建 FK。
- 硬刪除；`IsDeleted` 不使用。

### 3.2 表 `accounting_variation_orders`

欄位 snake_case：`id, site_category_dict_id, event_at, before_at, after_at, before_photo_id, after_photo_id, remark, labor_days, version, created_at, updated_at, is_deleted, deleted_at`。

- `event_at` / `before_at` / `after_at`：nullable `timestamp with time zone`。
- `remark`：nullable `varchar(2000)`。
- 索引：`(site_category_dict_id, event_at)`、`before_photo_id`、`after_photo_id`；不建唯一索引。
- 無 FK；EF `HasOne(...).WithMany().HasForeignKey(...).OnDelete(DeleteBehavior.NoAction)`；migration 生成後用 raw SQL `DROP CONSTRAINT IF EXISTS` 補掉（參考 `20261122091500_DropAllForeignKeys.cs`）。
- 不加 global query filter。

### 3.3 DbContext

`ErpDbContext` 加 `DbSet<VariationOrder>`；`ToTable("accounting_variation_orders")`；`Remark` max 2000；`Version` concurrency token；三個 `HasOne`；上述索引。

## 4. 字典與文件

- `SeedData` 新增群組 `AccountingVariationOrder`（「變更單據照片」，排序 5）與項目 `photo`（「變更單據照片」，排序 1）。
- `FileService.FileTypeGroups` 加 `"AccountingVariationOrder"`；與 `Accounting` 一樣只允許 Admin 上傳／列表／下載（`上传Async` 的 group 判斷、非 Admin 過濾）。
- `FileService` 加 `FindAsync(Guid id)` 回 `FileItem?`（含 `TypeDict`），供 VO 校驗。
- 地盤沿用 `AccountingSiteCategory` / `DictTreeSelect`。

## 5. API

全部掛在 `/api/variation-orders`，`RequireAuthorization("admin")` + `ExceptionProblemFilter`；新檔 `backend/Features/VariationOrder/Endpoints/VariationOrderEndpoints.cs`，`Program.cs` 呼叫 `MapVariationOrderEndpoints()`。DTO 時間用 `DateTimeOffset?`，實體存 UTC `DateTime?`。

| 方法 | 路徑 | 說明 |
|------|------|------|
| GET | `/api/variation-orders` | 分頁列表 |
| GET | `/api/variation-orders/{id}` | 詳情 |
| POST | `/api/variation-orders` | 新增 |
| PUT | `/api/variation-orders/{id}` | 更新（Version） |
| DELETE | `/api/variation-orders/{id}` | 硬刪除 + 清理照片 |
| GET | `/api/variation-orders/for-export` | 匯出資料（不限筆數） |

### 5.1 列表

`GET /api/variation-orders?siteCategoryId=&startAt=&endAt=&page=1&pageSize=20`

- `siteCategoryId` 可空，含下級。
- `startAt` / `endAt` 可空；只給一側就只過濾該側（`>= start` 或 `< end`）。
- 無時間範圍含 `EventAt=null`；有任一側範圍排除 null。
- 排序 `EventAt DESC NULLS LAST, CreatedAt DESC`。
- 回 `PagedResult<VariationOrderListResponse>`；欄位：`Id, SiteCategoryDictId, SiteName, SitePath, EventAt?, BeforePhotoId?, AfterPhotoId?, Remark?, LaborDays?, CreatedAt, Version`。

### 5.2 新增／更新

Body：`siteCategoryDictId`（Required）、`eventAt?`、`beforeAt?`、`afterAt?`、`beforePhotoId?`、`afterPhotoId?`、`remark?`、`laborDays?`；更新另加 `version`。

- 地盤必須存在、屬 `AccountingSiteCategory`。
- EventAt 有值 → UTC；Remark trim 後空存 null（≤2000 字）；LaborDays 不做範圍校驗。
- 照片若有值：存在、類別正確、未被其他 VO 使用；可兩張都 null。
- 更新：版本不符 → 409；保存成功後舊照片 `删除Async`（軟刪除），失敗只記 log。
- 新增成功 201 + Location；更新 200。

### 5.3 刪除

找 tracked（404）→ 記照片 id → `Remove` + save → 逐個 `删除Async`；失敗只記 log；204。

### 5.4 匯出

`GET /api/variation-orders/for-export?siteCategoryId=&startAt=&endAt=`

- 地盤必填；日期可空；只給一側就只過濾該側；`start > end` 回空列表。
- 無日期範圍含 null；有任一側範圍排除 null；排序 `EventAt ASC NULLS LAST, CreatedAt ASC`。
- 不限筆數；0 條回 200 空 `Items`。
- 回 `VariationOrderExportResponse(SiteCategoryDictId, SiteName, SitePath, Items)`；Item：`Id, EventAt?, BeforePhotoId?, AfterPhotoId?, Remark?, LaborDays?, SiteName, SitePath`。

### 5.5 圖片上傳

沿用 `POST /api/storage/files?type={photoTypeId}`：前端取 `AccountingVariationOrder` 的 `photo` 字典 id → `uploadFile` → 拿 fileId 放進新增／更新。

### 5.6 錯誤

記錄不存在 → 404；業務／參數 → 400；非 Admin storage → 403；版本衝突 → 409；IO → 500。

## 6. 前端

### 6.1 菜單／路由

- `MainLayout.vue` 的 `menus` 加：`{ path: '/variation-orders', name: 'variation-orders', title: '變更單據', icon: 'image' }`，位置在 accounting 與 storage 之間（同級）。
- `visibleMenus` 過濾加 `menu.name !== 'variation-orders'`（與 accounting 一樣 Admin only）。
- Router：`/` children 加 `{ path: 'variation-orders', name: 'variation-orders', component: VariationOrderView, meta: { requiresAuth: true, title: '變更單據' } }`；另加 top-level `/print/variation-order`（`VariationOrderPrintView`，`requiresAuth`），不經 `MainLayout`。

### 6.2 列表頁

- 篩選：地盤 `DictTreeSelect`、事件日期範圍；查詢／重置。
- 表格：序號、地盤、事件時間（空「—」）、Before/After 縮圖（`PhotoThumb` 取 blob）、備註、工數、操作（詳情／編輯／刪除）。
- 分頁 20；空狀態／loading；刪除二次確認。
- 詳情：大圖並排、地盤／時間／備註／工數、編輯／刪除／關閉。

### 6.3 新增／編輯

- 地盤必填；事件時間可空（預設現在，送 `toISOString()` 或 null）；Before/After 可空；備註可空；工數可空。
- 校驗：只有地盤必填；不設「至少一張圖」／「備註非空」。
- 保存成功關閉 + 刷新；失敗保留表單與圖片。
- 取消：刪除本次新上傳且未保存的 fileId；不動原有圖片。
- 編輯替換圖片：先上傳新圖，保存後後端軟刪舊圖；表單不顯示 `BeforeAt/AfterAt`，但原樣帶回 PUT。

### 6.4 `VariationPhotoUpload`

點擊／拖放 → 檢查 image → `compressImage` ≤4MB → `uploadFile(photoTypeId)` → emit fileId；`PhotoThumb` 預覽；移除；上傳中禁用保存。

### 6.5 匯出對話框

- 打開帶入列表的地盤／日期範圍；地盤變更且 Project 未被手改 → 更新為 `SitePath`。
- Ref 預設 `HKU-VO-{yyyyMMdd}`；Date 今天；To 空 placeholder；Attn 空；均可清空。
- 流程：同步 `window.open('', '_blank')` → 列表端點 `page=1,pageSize=1` 查 total（日期空就不帶）→ 0 關閉分頁提示（不設上限）→ 否則 `router.resolve` href 設 `win.location.href`。
- Query：`siteCategoryId, to, attn, ref, date, project`；`startAt / endAt` 有日期才帶；由 router 編碼。
- 日期範圍本地 → `startAt` 當天 00:00、`endAt` 次日 00:00（排他）。

### 6.6 列印頁

資料：讀 query（`siteCategoryId` 必填，日期可缺）→ `for-export` → 0 條顯示「沒有資料」→ 逐張 `getFileBlob` 建 object URL（失敗留白）→ 卸載 revoke → loading。

分頁純函數 `paginateVariationOrder(items, rowsPerPage=2)`（`utils/variationOrderPrint.ts`）：

- 每頁 2 行；最後一頁 2 行 → 額外 0 行簽名頁；1 行 → 同頁放合計／簽名。
- 回 `{ rows, showSummary }`；頁碼 index + 1。

頁面：

- 每頁信頭（`/msucce-logo.png` + 公司名）。
- 第 1 頁 To/Attn/Ref/Date 雙線表（Attn 空保留行）+ Project 細線。
- 表格第 1 頁表頭 `# | Before | After | Remark`，續頁不重複；行高 64mm；空圖留白；Remark 區：EventAt 小字（有才顯示）→ Remark（有才顯示）→「所需 N 工」（有才顯示）；不做重複偵測。
- 最後／簽名頁：合計框「以上更改均已起貨」+ 有工數則「，所需工數總和為 N 工」；簽名區 `For and on behalf of` / `Msucce Engineering CO., Ltd` / 空白線 / `(Company Chop & Signature)`。
- 頁腳頁碼（只有數字）。

CSS：`@page A4 margin 0`；`.a4-page` 210×297mm、padding 12/14/14、`page-break-after`；表格 fixed、欄寬 10/56/56/56mm；圖片 `max-height: 62mm; object-fit: contain`；`print-color-adjust: exact`；列印隱藏 `.no-print`。

工具列：列印／另存 PDF（`window.print()`）、返回 `/variation-orders`、提示關閉頁眉頁腳；不自動列印。Logo 從範本 PDF 裁 `frontend/public/msucce-logo.png`；有高清替換。

## 7. 檔案清單

**後端新增**：`backend/Features/VariationOrder/Entities/VariationOrder.cs`、`Repositories/VariationOrderRepository.cs`、`Services/VariationOrderService.cs`、`Endpoints/VariationOrderEndpoints.cs`、migration、`VariationOrder.http`。
**後端修改**：`backend/Data/ErpDbContext.cs`、`backend/Common/SeedData.cs`、`backend/Features/Storage/Services/FileService.cs`、`backend/Program.cs`。

**前端新增**：`frontend/src/views/variationOrder/VariationOrderView.vue`、`VariationOrderFormDialog.vue`、`VariationOrderPrintView.vue`、`VariationOrderExportDialog.vue`、`components/variationOrder/VariationPhotoUpload.vue`、`PhotoThumb.vue`、`utils/variationOrderPrint.ts`、`api/variationOrder.ts`、`scripts/check-variation-order.ts`、`public/msucce-logo.png`。
**前端修改**：`frontend/src/layouts/MainLayout.vue`、`frontend/src/router/index.ts`、`frontend/package.json`（check script）。

## 8. 測試與驗證

後端 Checks（`tests/Accounting.Checks`）：

- 新增：只有 Before／只有 After／兩張都空／無備註／無事件時間 → 成功；缺地盤 → 400；Remark 超 2000 字 → 400。
- 有提供照片但 fileId 不存在／類型錯 → 400。
- 列表：地盤含下級；日期邊界；只給 start／只給 end；無範圍含 null、有任一側範圍排 null；排序。
- 更新版本正確／過期 409；替換照片舊 `FileItem` 軟刪（整合）。
- 刪除記錄硬刪 + 照片軟刪（整合）。
- 匯出 0 → 200 空；只給 start／只給 end；`start > end` 空；無範圍含 null、有任一側範圍排 null。
- 非 Admin → 403（代表端點）。

前端：

- `pnpm -C frontend run check` 執行 `check-variation-order.ts`：0 → 空、1 → 1 頁、2 → 2 頁、3 → 2 頁、4 → 3 頁、5 → 3 頁（依 2 行／頁 + 簽名頁規則）。
- 手動 Chrome／Edge：A4、每頁信頭、第 1 頁資料區、續頁不重複表頭；圖片／空行正常；合計／簽名／頁碼正確；另存 PDF 可開；匯出對話框帶入列表篩選；0 條提示。

```powershell
dotnet build backend/MC.Erp.slnx
dotnet run --project tests/Identity.Checks/Identity.Checks.csproj -c Release
dotnet run --project tests/Accounting.Checks/Accounting.Checks.csproj -c Release
dotnet run --project tests/Attendance.Checks/Attendance.Checks.csproj -c Release
pnpm -C frontend run build
pnpm -C frontend run check
pwsh -File scripts/check.ps1
pwsh -File scripts/check-docs.ps1
```

三個 Checks 不可並行（共用 Release 輸出，會 CS2012）。

## 9. 文檔同步

- `specs/status.md`：新增「變更單據」入口（與會計收據同級，`/variation-orders`）、Admin、端點、列印頁。
- `specs/architecture.md`：目錄樹（`Features/VariationOrder`）、`accounting_variation_orders` 表／索引、字典群組。
- `specs/domain/variation-order.md`：新增 domain 文檔（欄位、可空、地盤含下級、不限筆數、PDF 版式、UTC／本地）。
- `specs/design-system.md`：A4 列印頁模式。
- `specs/README.md`：索引加新 domain 文檔。
- 本設計文檔。

## 10. 風險與取捨

- **瀏覽器列印版式差異**：`@page` + padding + 提示；以 Chrome 實測。
- **照片高度不一**：固定 2 行／頁 + `page-break-inside: avoid` + max-height；頁數較多。
- **筆數多時列印負擔**：不設硬上限；頁數／圖片多時由使用者自行分批，必要時提示。
- **孤兒圖片**：取消時清理本次新上傳；崩潰／斷線可能留孤兒，存儲頁手動刪。
- **EXIF 方向**：瀏覽器自動轉正；歪圖後續加旋轉。
- **事件時間可空**：有任一側範圍排除 null；匯出日期可空以包含全部；排序 null 最後。
- **簽名／章**：本版空白，未來基礎數據配置。
- **Before/After 各自時間**：只存不用，未來 UI 加。

## 11. 實作順序

實體／DbContext／migration／seed → `FileService` → Repository／Service／Endpoints／`.http` → Checks → 前端 API／菜單／路由／列表／表單／上傳 → 匯出／列印／logo／純函數 → 文檔／驗證／手動列印。

## 12. 驗收

- 菜單與「會計收據」同級（不是子菜單），非 Admin 看不到。
- 可新增含／不含圖片、備註、事件時間的記錄；只有地盤必填。
- 列表篩選／分頁／編輯／刪除正常。
- 匯出對話框帶入列表篩選，日期可空；0 條提示；不設筆數上限；A4 預覽版式與範本一致。
- 另存 PDF 正常；無新依賴；DB 無 FK；`scripts/check.ps1` 全綠。
