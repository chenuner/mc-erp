# design-system.md — 前端設計系統

> 決定"長什麼樣"。所有前端頁面的視覺與交互依據，與 tech-stack.md / architecture.md 並列。
>
> 原則：**專業工程感，數據高可讀，克制不炫技。** 一份文件夠用，不拆多文件。

---

## 風格定位

**Data-Dense Dashboard（數據密集型儀表盤）+ 專業工程感** — 建築管理行業氣質：沉穩、清爽、高效。

- KPI 卡片、圖表、數據表格網格化佈局，空間高效、數據可見性最大化
- 淺色工作區 + 深色側邊欄的對比佈局
- 拒絕通用後台模板臉、拒絕華麗堆砌

---

## 布局

- **左側深色固定導航**：四大模組（考勤 / 會計 / 文件 / 系統）+ 二級菜單，可折疊
- **頂部工具欄**：麵包屑、全局搜索、通知、當前用戶
- **內容區**：卡片化分區，統一柵格，間距只用 16px / 24px 兩檔
- 各頁面容器最大寬度一致，任何分辨率不留水平滾動

---

## 色彩

工程藍主色（安全帽 / 工程圖意象），語義化狀態色貫穿各模組。

| 角色 | 色值 | 用途 |
|------|------|------|
| 主色 | `#1D5BBF` | 主按鈕、鏈接、激活態 |
| 主色亮 | `#2E73E8` | hover / 漸變輔助 |
| 主色淺底 | `#E8F0FC` | 選中行、標籤底色、信息面板 |
| 頁面背景 | `#F5F7FA` | 內容區底色 |
| 卡片背景 | `#FFFFFF` | 卡片、表格、表單容器 |
| 側邊欄 | `#1B2432` | 深色導航底色 |
| 主文本 | `#1F2937` | 標題、正文 |
| 次要文本 | `#6B7280` | 描述、佔位、輔助說明 |
| 側邊欄文本 | `#C9D4E4` | 導航菜單文字 |
| 成功 | `#18A058` | 已審計、已月結、正常打卡 |
| 警告 | `#E6A23C` | 遲到、臨期、識別失敗 |
| 危險 | `#D9363E` | 刪除、異常、超支 |

### Element Plus 主題變量映射

統一在 `frontend/src/styles/` 下覆蓋 CSS 變量，禁止頁面內寫死色值：

```css
:root {
  --el-color-primary: #1D5BBF;
  --el-color-success: #18A058;
  --el-color-warning: #E6A23C;
  --el-color-danger:  #D9363E;
  --el-border-radius-base: 8px;
}
```

---

## 字體

- 中文：`PingFang SC` → `Microsoft YaHei` → 系統無襯線，font-display 無阻塞
- 數字：金額、日期、工時等關鍵數字字段一律 `font-variant-numeric: tabular-nums` 對齊
- 層級：

| 層級 | 字號/字重 | 用途 |
|------|-----------|------|
| 頁面標題 | 24px / 600 | 頁面名稱 |
| 區塊標題 | 18px / 500 | 卡片、分區標題 |
| 正文 | 14px / 400 | 表格、表單、正文 |
| 輔助 | 12px / 400 | 註釋、標籤、時間戳 |

---

## 日期與時間格式（強制）

- **時區**：全站一律按**北京時間（UTC+08:00）**顯示與輸入，不跟瀏覽器時區走。後端存 `timestamptz`（絕對時刻）；前端只用 `frontend/src/utils/time.ts` 的函數換算，禁止直接用 `new Date().getFullYear()` / `getHours()` / `Intl.DateTimeFormat` 不帶時區 / `toLocaleString` 這類本地時區方法。
- **只允許兩種格式，不許有第三種**：

| 精度 | 格式 | 例子 |
|------|------|------|
| 日期 | `YYYY-MM-DD` | `2026-12-04` |
| 日期時間 | `YYYY-MM-DD HH:mm:ss` | `2026-10-14 09:13:00` |

- 空值：日期回空字串，日期時間回 `—`。
- **不要**用「2026年12月4日」「上午12:00」「12/04/2026」「2026-12-04T09:13:00Z」等任何其他寫法。
- `utils/time.ts` 出口：`formatBeijingDate(value)`（日期精度）、`formatBeijingDateTime(value)`（時間精度）、`beijingDayStart(str)`（日期篩選轉 UTC 當天 00:00）、`addBeijingDays(str, n)`、`beijingParts(value)`（自組字串時用）。
- Element Plus 日期篩選 `value-format="YYYY-MM-DD"`；需要日期時間輸入用 `type="datetime"` + `format="YYYY-MM-DD HH:mm:ss"`，送入前用 `utils/time.ts` 轉 ISO。

---

## 組件風格（Element Plus 定制）

- **圓角**：卡片 / 輸入框 / 按鈕 8px，標籤等小元素 6px
- **卡片**：1px 邊框（`#E5E7EB`）+ 輕投影；hover 陰影加深 + 微上浮，過渡 200ms
- **表格**：斑馬紋、行 hover 高亮、固定表頭、列寬可配置；數據密集表必須帶篩選
- **分頁**：一律用 `frontend/src/components/AppPagination.vue`，不要直接寫 `el-pagination`；預設每頁 `[20, 50, 100]`，版式固定 `total, prev, pager, next, sizes`，換頁/換每頁條數用 `@current-change` / `@size-change`
- **按鈕**：主操作工程藍；危險操作（刪除、月結）紅色 + 二次確認對話框
- **表單**：Element Plus 內置校驗規則，即時反饋；輸入框必須有 label，禁止純佔位符
- **裁剪對話框**：打開就自動框住紙張內容（`utils/receiptDetect.ts` 按紙面亮度 + 筆畫鄰居關係推算），toolbar 留「自動框選」可重試；框一定落在畫布內，不留白邊
- **空狀態**：SVG 插畫 + 一句引導文案，不堆文字
- **頁籤**：膠囊化（圓角激活態）

---

## 圖標

- 全部使用 **Lucide 線性 SVG 圖標**，24x24 基準，線寬 1.5-2px
- **禁止 emoji 圖標**，禁止混用多套圖標風格
- 用 `lucide-icons` 技能獲取與定制

---

## 交互與動效

- 過渡統一 150-300ms；hover 用顏色 / 陰影反饋，**不用 scale 位移**（避免佈局抖動）
- 所有可點擊元素 `cursor: pointer`，鍵盤焦點態可見
- 異步加載一律 skeleton 屏或 spinner，禁止空白等待；提交按鈕 loading → 成功/失敗消息
- 動效僅限：路由切換淡入、統計卡計數動畫、加載指示器；裝飾性無限動畫禁止
- 尊重 `prefers-reduced-motion`

---

## 圖表

| 場景 | 圖表類型 | 要點 |
|------|---------|------|
| 薪酬 / 工數月度趨勢 | 折線圖 | 多序列用區分色，20% 透明度填充 |
| 各地盤支出對比 | 橫向柱狀圖 | 降序排列（未指定壓最後）+ 柱右數值標籤；超過 10 條合併「其他（N 個）」 |
| 支出分類佔比 | 環形圖 | Top 7 + 其他，中心放 HKD 總計；固定 8 色板 |

- 圖表庫統一使用 **ECharts**（已列入 tech-stack.md），不引入第二個圖表庫；一律經 `AppChart.vue` 包裝（自適應容器 + resize），頁面不直接 `echarts.init`
- 儀表盤趨勢：近 12 個月折線，`smooth` + 20% 面積；色板 `#1D5BBF` `#2E73E8` `#5B9BF0` `#8FBDF6` `#B7D2FA` `#D3E3FC` `#E8F0FC` `#9CA3AF`
- 色盲無障礙：趨勢線附加圖案區分，關鍵圖表提供數據表下載

---

## A4 列印頁

用於「變更單據」等可另存 PDF 的報表頁；不經 `MainLayout`，由獨立 top-level 路由承載。

- 頁面：`.a4-page` 固定 `210mm × 297mm`（`min-height`），`padding: 12mm 14mm 14mm`，`page-break-after: always`；最後一頁取消。
- 紙張：`@page { size: A4; margin: 0 }`；列印時隱藏 `.no-print` 工具列，背景白色。
- 表格：`table-layout: fixed`；`# | Before | After | Remark` 欄寬約 `10 / 56 / 56 / 56mm`；行高 64mm；圖片 `max-height: 62mm; object-fit: contain`，空圖留白。
- 分頁：每頁 2 行；最後一頁剛好滿行時追加 0 行簽名頁；續頁不重複表頭。
- 信頭：每頁 logo + 公司中英文名；第 1 頁 To/Attn/Ref/Date 雙線表 + Project 細線。
- 頁腳：只有數字頁碼；簽名區留空白，不自動蓋章。
- 工具列：`列印／另存 PDF`（`window.print()`）、返回；提示選 A4、關閉瀏覽器頁眉頁腳；**不自動列印**。
- 顏色：列印頁用黑 / 白 / 灰，不依賴主題色；`print-color-adjust: exact` 保留必要的底色。

---

## 無障礙

- 文本對比度 ≥ 4.5:1（深色側邊欄文本用 `#C9D4E4`，不用更暗）
- 表單輸入必須關聯 label；顏色不是唯一狀態指示（配圖標 / 文字）
- 鍵盤可完成全部操作，焦點環可見

---

## 反模式（禁止）

- 華麗堆砌、模板臉、過度裝飾（ornate design）
- 無篩選 / 無分頁的數據表格
- 裝飾性無限循環動畫
- emoji 圖標、scale 位移 hover
- 頁面內寫死色值，繞過主題變量
- 引入第二個 UI 庫或未列入 tech-stack 的表單校驗庫（如 VeeValidate）

---

## 交付檢查清單

- [ ] 無 emoji 圖標，圖標全部 Lucide、尺寸統一
- [ ] 可點擊元素 `cursor: pointer`，hover 有明確反饋
- [ ] 過渡 150-300ms，無佈局抖動
- [ ] 淺色模式文本對比 ≥ 4.5:1
- [ ] 異步操作有 skeleton / spinner / 提交反饋
- [ ] 響應式：1024px / 1440px 無水平滾動
- [ ] 表單有 label、鍵盤焦點可見
- [ ] 色值全部走主題變量
