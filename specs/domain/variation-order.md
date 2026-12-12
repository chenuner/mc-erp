# variation-order.md — 變更單據

> 工地「變更前 / 變更後」照片、備註、事件時間、地盤的扁平記錄；按地盤 + 可選日期匯出成 A4 PDF。
>
> 菜單與「會計收據」**同級（兄弟，不是子菜單）**；後端獨立 `Features/VariationOrder` / `/api/variation-orders`。只有 Admin。
>
> 列印信頭與簽名區的文字／圖片讀「共用設定」（`sys_settings`）；空值回內建預設，不影響 To/Attn/Ref/Date/Project、表格與分頁。

---

## 資料模型

`VariationOrder`（`backend/Features/VariationOrder/Entities/VariationOrder.cs`，繼承 `AuditableEntity`）：

| 欄位 | 型別 | 必填 | 說明 |
|------|------|------|------|
| `SiteCategoryDictId` | `Guid` | 是 | `AccountingSiteCategory` 字典項 |
| `EventAt` | `DateTime?` | 否 | 事發時間，存 UTC（`timestamptz`）；前端一律按北京時間顯示 `YYYY-MM-DD HH:mm:ss`（見 `specs/design-system.md`） |
| `BeforeAt` / `AfterAt` | `DateTime?` | 否 | 預留，本版 UI 不顯示；PUT 原樣帶回 |
| `BeforePhotoId` / `AfterPhotoId` | `Guid?` | 否 | `FileItem`；可同時為 null |
| `Remark` | `string?` | 否 | ≤2000 字；空白存 null |
| `LaborDays` | `int?` | 否 | 可空；後端不設範圍，前端 `min=0` |
| `Version` | `Guid` | 是 | 併發 token；每次更新換新值 |

- 一組 Before/After = 一條記錄；匯出時才合併成多行。
- **硬刪除**：刪記錄不靠 `IsDeleted`，照片另行軟刪除。
- 不建 FK；照片／地盤完整性由 `VariationOrderService` 寫入前檢查。

### 表 `accounting_variation_orders`

`id, site_category_dict_id, event_at, before_at, after_at, before_photo_id, after_photo_id, remark, labor_days, version, created_at, updated_at, is_deleted, deleted_at`

- `event_at` / `before_at` / `after_at`：nullable `timestamp with time zone`。
- `remark`：nullable `varchar(2000)`。
- 索引：`(site_category_dict_id, event_at)`、`before_photo_id`、`after_photo_id`；不建唯一索引。
- 三個 `HasOne` 導航只供 EF 聯表；migration 產生的 FK 必須用 raw SQL `DROP CONSTRAINT IF EXISTS` 補掉。
- 不加 global query filter。

---

## 字典與文件

- 新增分組 `AccountingVariationOrder`（「變更單據照片」，排序 5）與項目 `photo`（「變更單據照片」，排序 1）。
- `FileService.FileTypeGroups` 加 `AccountingVariationOrder`；與 `Accounting` 一樣只允許 Admin 上傳／列表／下載（非 Admin 列表回 200 + 空／過濾，上傳／下載 403）。
- `FileService.FindAsync(Guid id)` 回 `FileItem?`（含 `TypeDict`），供照片校驗。
- 地盤沿用 `AccountingSiteCategory` / `DictTreeSelect`，選上級含下級。

照片校驗（新增／更新時，有值才檢）：

1. `FileItem` 存在；
2. `TypeDict.GroupName == "AccountingVariationOrder"`；
3. `ContentType` 以 `image/` 開頭；
4. `SizeBytes <= UploadLimits.ImageBytes`（4MB）；
5. 未被其他變更單據使用（`AnyAsync`，排除自己）；
6. Before/After 可同時為 null，不設「至少一張」。

---

## API

全部 `/api/variation-orders`，`RequireAuthorization("admin")` + `ExceptionProblemFilter`。

| 方法 | 路徑 | 說明 |
|------|------|------|
| GET | `/api/variation-orders` | 分頁列表；`siteCategoryId` 可空 |
| GET | `/api/variation-orders/{id}` | 詳情 |
| POST | `/api/variation-orders` | 新增，201 + Location |
| PUT | `/api/variation-orders/{id}` | 更新；版本不符 409 |
| DELETE | `/api/variation-orders/{id}` | 硬刪除 + 清照片，204 |
| GET | `/api/variation-orders/for-export` | 匯出資料；**地盤必填**，不限筆數 |

### 列表

`GET /api/variation-orders?siteCategoryId=&startAt=&endAt=&page=1&pageSize=20`

- `siteCategoryId` 可空，null = 全部；有值時先 `SubtreeIdsAsync` 擴張成自己 + 下級。
- `startAt` / `endAt` 可空；只給一側就只過濾該側（`>= start` 或 `< end`）。
- 無時間範圍含 `EventAt=null`；有任一側範圍自然排除 null。
- `startAt > endAt` 回 200 空頁。
- 排序：`EventAt DESC NULLS LAST, CreatedAt DESC`。
- `PagedResult<VariationOrderListItem>`：`Id, Version, SiteCategoryDictId, SiteName, SitePath, EventAt?, BeforePhotoId?, AfterPhotoId?, Remark?, LaborDays?, CreatedAt`。列表不含 `BeforeAt/AfterAt`。

### 新增／更新

Body：`siteCategoryDictId`（必填）、`eventAt?`、`beforeAt?`、`afterAt?`、`beforePhotoId?`、`afterPhotoId?`、`remark?`、`laborDays?`；更新另加 `version`。

- 地盤必須存在且屬 `AccountingSiteCategory`，否則 400。
- `EventAt` 有值 → `DateTimeOffset` 轉 UTC 存；`Remark` trim 後空存 null。
- 更新版本不符 → `DbUpdateConcurrencyException` → 409；保存成功後舊照片 `FileService.删除Async`（軟刪除），失敗只記 log，不回滾。
- 新增成功 201；更新 200。

### 刪除

找 tracked（404）→ 記照片 id → `Remove` + save → 逐個軟刪照片；失敗只記 log；204。

### 匯出

`GET /api/variation-orders/for-export?siteCategoryId=&startAt=&endAt=`

- `siteCategoryId` 必填；含下級。
- 日期可空；只給一側就只過濾該側；無範圍含 null，有任一側排除 null。
- 排序：`EventAt ASC NULLS LAST, CreatedAt ASC`。
- **不限筆數**；0 條回 200 空 `Items`。
- 回 `VariationOrderExport(SiteCategoryDictId, SiteName, SitePath, Items)`；Item：`Id, EventAt?, BeforePhotoId?, AfterPhotoId?, Remark?, LaborDays?, SiteName, SitePath`。

### 錯誤

記錄不存在 → 404；業務／參數 → 400；非 Admin storage → 403；版本衝突 → 409；IO → 500。

---

## 前端

### 菜單／路由

- `MainLayout.vue` 的 `menus` 在 accounting 與 storage 之間加 `{ path: '/variation-orders', name: 'variation-orders', title: '變更單據', icon: 'image' }`；`visibleMenus` 對非 Admin 隱藏（與 accounting 同）。
- `/` children 加 `/variation-orders`（`VariationOrderView`，`requiresAuth`）。
- 另加 top-level `/print/variation-order`（`VariationOrderPrintView`，`requiresAuth`），不經 `MainLayout`。

### 列表頁

- 篩選：地盤 `DictTreeSelect`、事件日期範圍；查詢／重置。
- 表格：序號、地盤、事件時間（空「—」）、Before/After 縮圖（`PhotoThumb` 取 blob）、備註、工數、詳情／編輯／刪除。
- 分頁 20；刪除二次確認（提示照片一併刪除）。
- 詳情：大圖並排、地盤／時間／備註／工數／建立時間。

### 新增／編輯

- 只有地盤必填；事件時間可空（預設現在，送 ISO 或 null）；Before/After 各自可空；備註／工數可空。
- 保存成功關閉 + 刷新；失敗保留表單與圖片。
- 取消：刪除本次新上傳且未保存的 fileId；不動原有圖片。上傳中／保存中禁用上傳與移除。
- 編輯替換圖片：先上傳新圖，保存後後端軟刪舊圖；表單不顯示 `BeforeAt/AfterAt`，但 PUT 原樣帶回。

### 圖片上傳元件

`VariationPhotoUpload`：點擊／拖放 → 檢查 image → `compressImage` ≤4MB → `uploadFile(photoTypeId)` → emit fileId；`PhotoThumb` 預覽；移除；上傳中／保存中禁用；`disabled` 由父層 `busy || !visible` 控制。

### 匯出對話框

- 打開帶入列表地盤／日期；`ref = HKU-VO-{yyyyMMdd}`、`date = 今天`、`project = 地盤路徑`；To/Attn 空；均可清空。
- `projectTouched`：手改 Project 後，切地盤不再覆蓋。
- 流程：先 `window.open('', '_blank')`（同步，避免被攔）→ 被擋提示 → 用列表端點 `page=1,pageSize=1` 查 total（日期空不帶）→ 0 條關閉分頁提示，不設上限 → 非 0 用 `router.resolve` 導向列印頁；失敗關閉分頁。
- Query：`siteCategoryId, to, attn, ref, date, project`；`startAt` / `endAt` 有日期才帶；日期本地 → `startAt` 當天 00:00、`endAt` 次日 00:00（排他）。

### 列印頁

- 讀 query（`siteCategoryId` 必填，日期可缺）→ `for-export` → 0 條「沒有資料」；逐張 `getFileBlob` 建 object URL（失敗留白）；卸載 revoke。
- 純函數 `paginateVariationOrder(items, rowsPerPage=2)`：每頁 2 行；最後一頁剛好 2 行 → 額外 0 行簽名頁；1 行 → 同頁放合計／簽名；回 `{ rows, showSummary }`。
- 每頁信頭讀共用設定：`LogoFileId`（失敗／未設回 `/msucce-logo.png`）＋ `CompanyNameZh` ＋ `CompanyNameEn`（空值回內建預設）。
- 第 1 頁 To/Attn/Ref/Date 雙線表（Attn 空保留行）+ Project 細線；表格表頭 `# | Before | After | Remark` 只在第 1 頁；行號全域遞增；續頁不重複表頭。
- 每行：EventAt 小字（有才顯示）→ Remark（有才顯示）→「所需 N 工」（`LaborDays` 非 null 才顯示）；空圖留白；行高 64mm。
- 最後／簽名頁：合計框「以上更改均已起貨」+ 有工數則「，所需工數總和為 N 工」；簽名區 `VOSignaturePrefix` / `VOSignatureCompanyName` / 簽名圖（左，max 55×22mm）＋公司章（右，max 30×30mm）/ 空白線 / `VOSignatureLabel`；無圖留白但保留 22mm 佔位；頁腳只有數字頁碼。
- CSS：`@page A4 margin 0`；`.a4-page` 210×297mm、padding 12/14/14mm、`page-break-after`；表格 fixed、欄寬 10/56/56/56mm；圖片 `max-height: 62mm; object-fit: contain`；列印隱藏 `.no-print`。
- 工具列：列印／另存 PDF（`window.print()`）、返回 `/variation-orders`、提示 A4／關閉頁眉頁腳；不自動列印。

### 共用設定（列印）

- 列印頁與單據資料並行 `getEffectiveSystemSettings()`；文字後端已補預設，前端再用 `EFFECTIVE_DEFAULTS` 兜底，API 失敗時整頁照常以常數 fallback 列印。
- 信頭：`CompanyNameZh` / `CompanyNameEn` / `LogoFileId`；Logo 未設或 blob 失敗保留 `/msucce-logo.png`。
- 簽名區：`VOSignaturePrefix` / `VOSignatureCompanyName` / `SignatureFileId`（左）/ `ChopFileId`（右）/ `VOSignatureLabel`；簽名／章圖片失敗留白。
- 圖片用 `getFileBlob` + object URL，卸載一併 revoke；`resolveDocumentAssets` 把三個 key 映射到 `logo` / `signature` / `chop`。
- 實機 3 條記錄 = **2 頁**：第 1 頁信頭＋表頭＋2 行，第 2 頁第 3 行＋合計＋簽名；改動簽名區後仍須維持 2 頁。
- 設定只覆蓋信頭／簽名區；To/Attn/Ref/Date/Project、表格與分頁 CSS 不動。

---

## 權限

- 菜單：非 Admin 隱藏；直接開頁顯示「僅管理員可存取」。
- API：`/api/variation-orders` 全部 `RequireAuthorization("admin")`；非 Admin 直接 403。
- Storage：`AccountingVariationOrder` 與 `Accounting` 同級，只允許 Admin 上傳／列表／下載。

---

## 驗證

```powershell
dotnet build backend/MC.Erp.slnx
dotnet run --project tests/Accounting.Checks/Accounting.Checks.csproj -c Release
dotnet run --project tests/Accounting.Checks/Accounting.Checks.csproj -c Release -- --integration
pnpm -C frontend run typecheck
pnpm -C frontend run check
pnpm -C frontend run build
pwsh -File scripts/check-docs.ps1
```

- 後端 Checks：只有 Before／只有 After／兩張都空／無備註／無事件時間可存；缺地盤 400；Remark 超 2000 400；照片不存在／類型錯／非圖片／>4MB／被別條用 400；日期邊界、null 規則、排序、版本 409、刪除清理、匯出 0 條／不限筆數、非 Admin 403。
- 共用設定：8 key seed、raw 與 effective 的分別、`PUT` 只改有帶的 key、圖片 key／分類／存在性／4MB 驗證、換圖清舊檔、非 Admin 403（`--integration`）。
- 前端純函數：0 → 空、1 → 1 頁、2 → 2 頁、3 → 2 頁、4 → 3 頁、5 → 3 頁（2 行／頁 + 簽名頁）。
- 手動：A4、每頁信頭、第 1 頁資料區、續頁不重複表頭；空圖／長備註不爆版；合計／簽名／頁碼；另存 PDF 可開；匯出對話框帶入列表篩選；0 條提示。

> 瀏覽器列印版式仍以 Chrome／Edge 實機為準；`scripts/check.ps1` 不包含手動列印。

---

## 非目標

- 後端 PDF、審批／狀態、圖片裁剪／旋轉／OCR。
- Before/After 各自時間的 UI（只存不用）。
- 多個地盤一份 PDF。
- To/Attn/Ref/Date/Project 預設、按地盤／用戶分開的設定、多份單據變體、設定歷史。
- 新依賴（QuestPDF / iText / pdf-lib / jsPDF / html2canvas 等）。
