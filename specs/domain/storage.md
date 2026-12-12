# 文件存儲（Storage）

> **管什麼**：文件元數據與物理文件的分離、MD5 去重、刪除語義、兩條下載路徑。
> **何時讀**：動 `Features/Storage`、上傳 / 下載 / 刪除、文件類別篩選時。
> **改到這裡要同步**：`specs/status.md` 的 Storage 條目。

---

- `IFileStorage` 接口抽象文件讀寫，定義在 `Storage/Services/`
- MVP 階段：`LocalStorageProvider` 實現，文件存本地磁盤
- 未來：換 `S3StorageProvider` / `OssStorageProvider` 只需改 DI 註冊，業務代碼不動
- 文件元數據（名稱、路徑、分類、權限）存數據庫，實際文件內容走 `IFileStorage`
- 上傳時流式計算 MD5，資料庫 `storage_files.Md5` 保存 32 位小寫十六進制摘要，不保存文件內容。歷史文件的 MD5 可為空，磁盤存儲名用 Guid + 原擴展名。
- **按 MD5 去重**：同內容在磁盤上只存一份。上傳時若已有同 MD5 且未刪除的記錄，就丟掉剛寫的那份、共用既有的 `StoredName`；每筆記錄仍各有一行（原名、類別、上傳人、時間各記各的），所以同一張圖可以一次當票據原圖、一次當考勤卡。MD5 為空的歷史資料不參與去重。
- 刪除是軟刪除，且**只有再沒有任何未刪除記錄指向同一個 `StoredName` 時才刪磁盤文件**——去重後一個物理文件可能被多筆記錄共用，少做這一步就會出現「刪了 A，B 的圖也不見了」。
- 下載有兩條路，職責不同：
  - `GET /api/storage/files/{id}/download` —— 按記錄取，**元數據（檔名、ContentType）一定屬於這筆記錄**；
  - `GET /api/storage/files/by-md5/{md5}/download` —— 內容尋址，去重後同一摘要的物理文件唯一，回最早上傳那一筆的元數據。
  - 前端預覽**按 id 取圖、按 MD5 做快取鍵**：同內容只下載一份、只快取一份，同時檔名和 ContentType 永遠正確。
- 上傳上限只有一處：`Common/Files/UploadLimits.cs`。`FileBytes` = **20 MB**（通用文件，與 Nginx `client_max_body_size` 對齊），超限回 400 驗證錯誤；`ImageBytes` = **4 MB**（票據原圖、考勤卡，由各自 Service 檢查）。前端 `frontend/src/utils/imageCompress.ts` 的 `MAX_UPLOAD_BYTES` 必須跟 `ImageBytes` 一致（`cropImage.ts` 原樣轉出，老 import 不必改）。
- 上傳前**一律先在前端壓縮**（`frontend/src/utils/imageCompress.ts`，純 Canvas，零依賴）：票據裁剪後壓到約 1.5 MB（質量下限 0.8）；考勤卡只降質量、**不縮像素**，目標 2 MB（OCR 小字優先）；文件庫只壓 JPEG 照片，長邊 2560、目標 600 KB，PNG / PDF / Office 原樣通過。全站只有 `compressCanvas` 一個 JPEG 出口，已達標的原圖不解碼、不重編，不會二次壓縮；壓縮失敗就原樣上傳，由後端 4 MB 上限兜底。
- 已入庫的圖片可以在文件庫操作列按「壓縮」（`compressArchiveImage`：長邊 2400、目標 400 KB；票據詳情頁**不再**提供壓縮按鈕，統一從這裡維護）→ `POST /api/storage/files/{id}/compress`：後端**原地換內容、id 不變**，票據原圖與考勤卡的引用照舊；`Md5` / `SizeBytes` / `ContentType` 一起更新，舊物理文件沒有其他記錄共用才刪。只允許內容是圖片的記錄，非圖片回 400。這是「歸檔低清版」，壓縮後再識別只用低清圖，前端確認框會先警告（考勤卡、未識別的票據尤其）；票據正在識別（`OcrStatus = Processing`）時後端直接 400，避免 OCR 讀到換到一半的圖。
- 圖片類型一律看**檔頭**（`Common/Files/ImageContent.cs`），只認 JPEG / PNG，不看副檔名、也不信瀏覽器給的 Content-Type；票據與考勤卡共用同一套判定，不要再各寫一份。
- 文件類別引用系統字典（`FileItem.Type`），但只認**白名單分組** `FileService.FileTypeGroups`（支出分類、票據類型、地盤分類、考勤卡圖片、變更單據照片、系統文件資產）。其他分組（職位分類、驗證分組）不能當文件類別，上傳會被拒——新增一類文件就在白名單加一個分組代碼。
- `SystemDocumentAsset`（系統文件資產）分組含 `logo`／`signature`／`chop` 三項，只服務「共用設定」的公司 Logo／簽名圖／公司章；與 `Accounting`、`AccountingVariationOrder` 同屬 **Admin-only**：非 Admin 的類別選項與列表被過濾（200 + 過濾）、按 MD5 取圖看不到，上傳／下載／刪除／壓縮直接 403。設定換圖時 `SystemSettingService` 呼叫 `FileService.删除Async` 清舊檔；舊檔仍被其他記錄共用時只軟刪該行、不刪磁盤（沿用 MD5 去重規則）。
- 類別選項由 `GET /api/storage/types` 提供（白名單分組 + 其字典項，含停用項），前端不再拉整份字典。
- 列表篩選：`type=<字典項 id>` 連同整棵子樹（子樹按 `ParentId` 走）；`type=group:<分組代碼>` 代表整個分組（分組在另一張表，沒有字典項 id）；不傳即全部。層級與停用規則見 [system-dict.md](system-dict.md)。
- 權限：目前只有 Admin / 非 Admin 粗粒度；會計分組的圖片不能經通用 Storage 接口繞過權限或刪除（`AccountingFileProtectionService` 擋住 Storage→Accounting 的直接依賴）。`FilePermission` 尚未實現。
