# 會計收據（Accounting）

> **管什麼**：票據欄位與必填規則、原圖裁剪上傳、OCR 識別、分類歸屬、ZIP 提取。
> **何時讀**：動 `Features/Accounting`、`ImageCropDialog`、票據識別或匯出時。
> **改到這裡要同步**：`tests/Accounting.Checks`（含整合檢查）、`specs/status.md` 的 Accounting 條目。

---

## 票據與原圖

- 票據可直接手動錄入（不必先有原圖），原圖可稍後補上或更換。前端只有一個「保存」動作，保存後即完成，沒有草稿狀態；必填為票據類型、支出分類（不能是 pending）及地盤分類。OCR 只在使用者按「OCR 識別」時執行，回傳建議欄位，由使用者決定是否填入（只填空白欄位），不直接改寫票據資料。
- **原圖一律先裁剪再上傳**：拍照 / 選圖後打開 `components/ImageCropDialog.vue`，拉框裁掉桌面、背景和手指，確認後才上傳；已保存的原圖可再按「裁剪原圖」下載回來重裁（等於更換原圖，會清掉舊的識別結果）。裁剪用原生 Canvas（`utils/cropImage.ts`），**不引入裁剪庫**，`specs/tech-stack.md` 沒有列的不裝。
  - 解碼時按 EXIF 轉正（手機直拍不會躺倒），另備「旋轉 90°」按鈕；支援自由 / 1:1 / 4:3 / 3:4 / 16:9 比例，鎖比例時以拖動位移推另一邊。
  - 預覽是縮到 1280px 的縮圖（拖框流暢），落盤才按原圖像素裁切，所以裁剪不會降低解析度。
  - 輸出統一 JPEG（先填白底，PNG 透明不會變黑），逐級降質、必要時縮尺寸，保證 ≤ 4 MB（後端 `ReceiptService.CheckImageAsync` 的上限）。選圖端放寬到 10 MB，因為大圖裁剪後會縮下來。
  - **打開裁剪會自動框選**：`utils/receiptDetect.ts` 在 640px 縮圖上按「紙面亮度 + 深色筆畫被紙面包圍」找票據外接矩形，預設框直接落在票上，不必每次手拉；不準可按 toolbar 的「自動框選」再試，仍找不到才退回九成框手動微調。初框按畫布顯示尺寸計算，不會出現比圖片還大的白邊框。
- **歸檔壓縮統一在文件庫做**：票據詳情頁只保留「更換原圖」（會清除舊識別結果）；要省空間請到「地盤文件」對圖片按「壓縮」（見 storage.md），原地換內容、`FileItemId` 不變，票據引用自動跟著換。
- `Receipt.SiteCategoryDictId` 引用 `AccountingSiteCategory` 字典（顯示名「地盤分類」），是票據唯一的地盤歸屬，同時決定導出 ZIP 的頂層目錄；考勤的打卡明細也用同一份名單（`AttendanceRecord.SiteDictId`），**會計與考勤共用一個地盤分組**，不再各自維護。
- `DocumentTypeDictId` 引用 `AccountingDocumentType`（receipt / invoice）。支出分類由 `Receipt.Type` 持有（`Accounting` 字典），沒有原圖也可保存；有原圖時同步寫入 `FileItem.Type`，供文件模組按分類展示。
- 金額 decimal(18,2)，票據日期 DateOnly；發票金額取 InvoiceTotal，不取可能含歷史欠款的 AmountDue，也不自動視為已付款。
- **金額一律另存港元**：保存票據時後端自動折算，`HkdAmount` / `ExchangeRate` / `ExchangeRateDate` 三欄隨票據保存。HKD 票據直接 `HkdAmount = Amount`、`ExchangeRate = 1`；其他幣種先查本地 `sys_exchange_rates`（7 天內可用），不夠新才打 Frankfurter（ECB）。匯率取「香港時間票據日或之前最近的交易日」，週末／假日沿用前一交易日，`ExchangeRateDate` 存實際交易日。
- 折算失敗（斷網、幣種查不到）**不擋保存**：三欄留空、後端記 Warning；到「系統設置 → 基礎數據 → 匯率管理」按「回填歷史票據」補齊。待補的定義是「有金額、有幣種，但 `HkdAmount` 為空」；回填不改 `Version`，不會讓別人手上的票據版本失效。
- 分類的停用與層級規則（上級停用→下級不可選、篩選含下級）見 [system-dict.md](system-dict.md)。

---

## OCR 識別

- `IOcrService` 位於 Common/Infrastructure/Ocr，使用官方 C# SDK `Azure.AI.DocumentIntelligence`；客戶端由 `DocumentIntelligenceClientProvider` 共用（考勤卡掃描用同一個 client）；憑據只從環境變量 `AZURE_DOC_ENDPOINT` / `AZURE_DOC_KEY` 讀取，代碼和 appsettings 不出現密鑰；收據中文識別須實測，不能保證準確率。
- 有原圖後才可識別。使用 Azure Document Intelligence `prebuilt-receipt`（收據 / 現沽單）及 `prebuilt-invoice`（發票按發票類型錄入）；只映射票據表需要的欄位（商戶 / 供應商、日期、金額、幣種、票據號碼），每個欄位帶 Azure 回報的置信度（0–1）；未識別的日期、金額及幣種保持空值。
- 置信度低於 0.80，或識別到欄位卻讀不出值（例如只認到貨幣符號 `$`、沒有金額）的欄位，標記為需人工複核，由前端提示使用者對照原圖核對。手持拍攝、褶皺反光、含手寫金額的單據識別率有限，識別結果不得當作已核對。
- 金額缺失時，從識別文字裡找「合計 / 總計 / TOTAL」等標籤後面的金額兜底：同一行優先，其次下一行的整行純數字；固定給 0.5 置信度並標記人工複核。只認明確的總額字眼，避免誤抓日期、電話或相機浮水印。
- 只保存及回傳票據欄位（商戶、日期、金額、幣種、票據號碼）與置信度；Azure 原始結果（pages / words / polygon）不入庫、不回前端，`OcrResultJson` 存的是識別建議本身。
- 僅 Admin 操作；會計圖片不能經通用 Storage 接口繞過權限或刪除。票據可經會計接口刪除（原圖一併清理），刪除不可復原。識別失敗保留原圖並可重試，識別結果不會覆寫票據欄位。
- 票據是**硬刪除**（`db.Receipts.Remove`，直接刪行）：會計憑證錄錯就重錄，不留刪除痕跡，所以沒有 `HasQueryFilter`／`IgnoreQueryFilters()`，`IsDeleted` 對票據永遠是 false、不參與任何查詢。金額一律用**銀行家捨入**（`decimal.Round(x, 2)`，中間值進偶數），OCR 出來的金額和薪酬表口徑一致。
- 識別期間 `OcrStatus` 為 `Processing`；成功為 `Succeeded`。任何異常（含未列舉的 SDK / JSON 例外）都在同一請求內收尾為 `Failed`，`OcrError` 寫入可讀原因並截斷到 255 字，另記 warning 日誌；不允許票據停在 `Processing`（3 分鐘後過期可重試只作兜底）。

---

## ZIP 提取

- 按票據日期（含起止日）、票據類型、支出分類及地盤分類提取全部匹配原圖為 ZIP，不限當前頁，不輸出 CSV；沒有原圖的票據不進 ZIP。
- **列表篩選一律含下級**（不加開關）；ZIP 提取另給「包含下級分類」開關（默認開，`includeDescendants=false` 才只取該分類本身）。子樹展開規則見 [system-dict.md](system-dict.md)。
- ZIP 文件夾用字典完整路徑（`沙田地盤 / 一樓 / 支出分類`），多層字典的同名下級不會擠進同一個文件夾；字典項找不到時退回票據上保存的名稱快照。MD5 僅作核對，不是文件地址或唯一鍵。
- ZIP 使用臨時文件，預設上限 5000 張 / 250 MB 原圖，完成或失敗後清理；第一版單圖上限 4 MB，與 Azure F0 相容。
- 單張原圖缺失（資料庫有記錄但磁盤檔案不在、或文件記錄已刪）只跳過該張，記 warning，並在 ZIP 根目錄附 `manifest.txt` 列出缺檔路徑與張數；只有**全部**都缺才報「票據原圖全部不存在，無法提取」。不允許一張壞圖讓整份導出 500。

---

## 工作台統計口徑

- 端點 `GET /api/accounting/stats/spending?month=YYYY-MM`（僅 Admin，`month` 缺省為香港當月，格式不對回 400）。
- 金額（合計、每日、分類、地盤、趨勢、上月）只算 `HkdAmount` 非空（已折算成港元）的票據，按 `ReceiptDate` 落在區間內；未折算的票據不計金額。
- 當月合計、張數、逐日合計（整月每天補零，方便直接畫日曆）、上月同口徑合計（`previousMonthTotalHkd`，上月沒有數據時回 null）。`receiptCount` 是當月**全部**票據張數（含未折算），所以它和金額不是同一個口徑；`pendingRateCount` 是「金額和幣種都填了、但還沒折算成港元」的張數，只填金額沒填幣種的不算進來（那種要回去補幣種）。
- 趨勢固定為當前查看月份往前 12 個月（含當月），缺月補零。
- 分類排行按支出分類（`type`）分組，後端回全部分類並算好 `share`（佔當月金額的比例，0–1、4 位小數）；前端取 Top 7，其餘合併成「其他」只為畫環形，不打回後端。
- 地盤排行按地盤分類（`siteCategoryDictId`）分組，未指定地盤的票據合成 `dictId = null`；前端最多畫 10 條、超出合併成「其他（N 個地盤）」，`dictId = null` 永遠壓最後。注意不是 `documentTypeDictId`（那是票據類型）。
- 金額一律港元、兩位小數；前端不做二次匯率換算。