<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, type Ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import AppIcon from '@/components/AppIcon.vue'
import { getFileBlob } from '@/api/storage'
import { getEffectiveSystemSettings } from '@/api/system'
import { variationOrdersForExport, type VariationOrderExportItem } from '@/api/variationOrder'
import { EFFECTIVE_DEFAULTS, effectiveText, resolveDocumentAssets } from '@/utils/documentSettings'
import { formatDateTime, paginateVariationOrder } from '@/utils/variationOrderPrint'

/**
 * 變更單據 A4 列印頁：不經 MainLayout，只有文件和列印工具列。
 * 查詢參數由匯出對話框用 router.resolve 產生；直接開網址時地盤仍是必填。
 */
const route = useRoute()
const router = useRouter()

function q(name: string): string {
  const value = route.query[name]
  return typeof value === 'string' ? value : ''
}

const siteCategoryId = q('siteCategoryId')
const header = {
  to: q('to'),
  attn: q('attn'),
  ref: q('ref'),
  date: q('date'),
  project: q('project'),
}
const range = {
  startAt: q('startAt') || undefined,
  endAt: q('endAt') || undefined,
}

const loading = ref(true)
const errorMessage = ref('')
const items = ref<VariationOrderExportItem[]>([])
const pages = computed(() => paginateVariationOrder(items.value))
const totalLabor = computed(() => items.value.reduce((sum, item) => sum + (item.laborDays ?? 0), 0))

/** object URL 以 item.id 為 key；載入失敗就留空，不顯示破圖。 */
const beforeUrls = ref<Record<string, string>>({})
const afterUrls = ref<Record<string, string>>({})
const objectUrls: string[] = []
let disposed = false

/**
 * 共用設定（effective）：文字已由後端補預設，這裡再用 EFFECTIVE_DEFAULTS 兜底，
 * 確保設定 API 失敗、資料為空或回應缺 key 時仍是原本的公司抬頭與簽名文字。
 */
const settings = ref<Record<string, string | null>>({})
const companyNameZh = computed(() =>
  effectiveText(settings.value.CompanyNameZh, EFFECTIVE_DEFAULTS.CompanyNameZh),
)
const companyNameEn = computed(() =>
  effectiveText(settings.value.CompanyNameEn, EFFECTIVE_DEFAULTS.CompanyNameEn),
)
const signaturePrefix = computed(() =>
  effectiveText(settings.value.VOSignaturePrefix, EFFECTIVE_DEFAULTS.VOSignaturePrefix),
)
const signatureCompanyName = computed(() =>
  effectiveText(settings.value.VOSignatureCompanyName, EFFECTIVE_DEFAULTS.VOSignatureCompanyName),
)
const signatureLabel = computed(() =>
  effectiveText(settings.value.VOSignatureLabel, EFFECTIVE_DEFAULTS.VOSignatureLabel),
)

/** Logo 一定有圖：沒設定或載入失敗都保留內建檔。 */
const logoUrl = ref('/msucce-logo.png')
/** 簽名／章是選配：沒設定或載入失敗就留白，靠 .signature-marks 的 min-height 佔位。 */
const signatureUrl = ref('')
const chopUrl = ref('')

async function loadSettingImage(fileId: string | null, target: Ref<string>) {
  if (!fileId) return
  try {
    const blob = await getFileBlob(fileId)
    if (disposed) return
    const url = URL.createObjectURL(blob)
    objectUrls.push(url)
    target.value = url
  } catch {
    /* 圖片失敗不影響列印；logo 保留預設，簽名／章留白 */
  }
}

/** 讀 effective 設定；任何失敗都吞掉，整頁照常以常數 fallback 列印。 */
async function loadSettings() {
  try {
    const rows = await getEffectiveSystemSettings()
    if (disposed) return
    const values: Record<string, string | null> = {}
    for (const row of rows) values[row.key] = row.value
    settings.value = values
    const assets = resolveDocumentAssets(values)
    await Promise.all([
      loadSettingImage(assets.logo, logoUrl),
      loadSettingImage(assets.signature, signatureUrl),
      loadSettingImage(assets.chop, chopUrl),
    ])
  } catch {
    /* 設定載入失敗：保留常數 fallback 與預設 logo，不令整頁失敗 */
  }
}

async function loadPhoto(fileId: string | null, target: Ref<Record<string, string>>, itemId: string) {
  if (!fileId) return
  try {
    const blob = await getFileBlob(fileId)
    if (disposed) return
    const url = URL.createObjectURL(blob)
    objectUrls.push(url)
    target.value = { ...target.value, [itemId]: url }
  } catch {
    /* 單張圖失敗不影響整頁，留白即可 */
  }
}

function printDocument() {
  window.print()
}

function backToList() {
  void router.push('/variation-orders')
}

onMounted(async () => {
  // 設定與單據並行；設定失敗不會 reject（loadSettings 自己吞錯），所以可安全 await。
  const settingsPromise = loadSettings()
  if (!siteCategoryId) {
    errorMessage.value = '缺少地盤參數，無法列印。'
    loading.value = false
    return
  }
  try {
    const result = await variationOrdersForExport({
      siteCategoryId,
      startAt: range.startAt,
      endAt: range.endAt,
    })
    if (disposed) return
    items.value = result.items
    await Promise.all(result.items.flatMap((item) => [
      loadPhoto(item.beforePhotoId, beforeUrls, item.id),
      loadPhoto(item.afterPhotoId, afterUrls, item.id),
    ]))
  } catch {
    if (!disposed) errorMessage.value = '載入變更單據失敗。'
  } finally {
    // 兩個請求同時開始、都在畫面落地前完成，避免先印預設值再跳成設定值。
    await settingsPromise
    if (!disposed) loading.value = false
  }
})

onBeforeUnmount(() => {
  disposed = true
  for (const url of objectUrls) URL.revokeObjectURL(url)
  objectUrls.length = 0
})
</script>

<template>
  <div class="print-shell">
    <div class="toolbar no-print">
      <el-button type="primary" @click="printDocument">
        <AppIcon name="file-text" :size="16" />列印／另存 PDF
      </el-button>
      <el-button @click="backToList">返回</el-button>
      <span class="toolbar-hint">在列印對話框選 A4，關閉瀏覽器頁眉頁腳。</span>
    </div>

    <div v-if="errorMessage" class="print-status">{{ errorMessage }}</div>
    <div v-else-if="loading" class="print-status">載入中…</div>
    <div v-else-if="items.length === 0" class="print-status">沒有資料</div>

    <template v-else>
    <section v-for="(page, pageIndex) in pages" :key="pageIndex" class="a4-page">
      <header class="letterhead">
        <img class="logo" :src="logoUrl" alt="MSUCCE" />
        <div class="company">
          <span class="company-cn">{{ companyNameZh }}</span>
          <span class="company-en">{{ companyNameEn }}</span>
        </div>
      </header>

      <template v-if="pageIndex === 0">
        <table class="info-table">
          <colgroup>
            <col class="info-label" />
            <col />
            <col class="info-label info-label-wide" />
            <col class="info-value" />
          </colgroup>
          <tbody>
            <tr>
              <th>To:</th>
              <td>{{ header.to }}</td>
              <td class="info-spacer"></td>
              <td class="info-spacer"></td>
            </tr>
            <tr>
              <th>Attn:</th>
              <td>{{ header.attn }}</td>
              <td class="info-spacer"></td>
              <td class="info-spacer"></td>
            </tr>
            <tr>
              <th>Ref. No.:</th>
              <td>{{ header.ref }}</td>
              <th>Date:</th>
              <td>{{ header.date }}</td>
            </tr>
          </tbody>
        </table>
        <div class="project-line">
          <span class="project-label">Project:</span>
          <span class="project-text">{{ header.project }}</span>
        </div>
      </template>

      <table v-if="page.rows.length > 0" class="grid">
        <colgroup>
          <col class="index" />
          <col class="before" />
          <col class="after" />
          <col class="remark" />
        </colgroup>
        <thead v-if="pageIndex === 0">
          <tr>
            <th>#</th>
            <th>Before</th>
            <th>After</th>
            <th>Remark</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="(item, rowIndex) in page.rows" :key="item.id">
            <td class="index">{{ pageIndex * 2 + rowIndex + 1 }}</td>
            <td class="before">
              <img v-if="beforeUrls[item.id]" :src="beforeUrls[item.id]" alt="Before" />
            </td>
            <td class="after">
              <img v-if="afterUrls[item.id]" :src="afterUrls[item.id]" alt="After" />
            </td>
            <td class="remark">
              <div v-if="item.eventAt" class="event-at">{{ formatDateTime(item.eventAt) }}</div>
              <div v-if="item.remark" class="remark-text">{{ item.remark }}</div>
              <div v-if="item.laborDays != null" class="labor">所需 {{ item.laborDays }} 工</div>
            </td>
          </tr>
        </tbody>
      </table>

      <div v-if="page.showSummary" class="summary-signature">
        <div class="summary-box">
          以上更改均已起貨<template v-if="totalLabor > 0">，所需工數總和為 {{ totalLabor }} 工</template>
        </div>
        <div class="signature">
          <div>{{ signaturePrefix }}</div>
          <div class="signature-company">{{ signatureCompanyName }}</div>
          <div class="signature-marks">
            <img v-if="signatureUrl" class="signature-image" :src="signatureUrl" alt="簽名" />
            <img v-if="chopUrl" class="chop-image" :src="chopUrl" alt="公司章" />
          </div>
          <div class="signature-line"></div>
          <div>{{ signatureLabel }}</div>
        </div>
      </div>

      <footer class="page-footer">{{ pageIndex + 1 }}</footer>
    </section>
    </template>
  </div>
</template>

<style scoped>
.print-shell { min-height: 100vh; padding-bottom: 24px; background: #eef1f5; }

.toolbar { position: sticky; top: 0; z-index: 10; display: flex; align-items: center; gap: 12px;
  flex-wrap: wrap; padding: 12px 16px; background: #fff; border-bottom: 1px solid var(--el-border-color); }
.toolbar-hint { color: var(--el-text-color-secondary); font-size: 13px; }

.print-status { width: min(210mm, calc(100% - 32px)); margin: 24px auto; padding: 24px;
  background: #fff; border-radius: 8px; text-align: center; color: var(--el-text-color-secondary); }

@page { size: A4; margin: 0; }
.a4-page { display: flex; flex-direction: column; width: 210mm; min-height: 297mm; padding: 12mm 14mm 12mm;
  box-sizing: border-box; page-break-after: always; background: #fff;
  color: #000; font-family: "Times New Roman", "SimSun", "Songti SC", "STSong", serif;
  print-color-adjust: exact; -webkit-print-color-adjust: exact; }
.a4-page:last-child { page-break-after: auto; }

.letterhead { display: flex; align-items: center; gap: 6mm; padding-bottom: 3.5mm;
  border-bottom: 3px double #000; }
.logo { width: auto; height: 20mm; object-fit: contain; }
.company { display: flex; flex-direction: column; gap: 1mm; }
.company-cn { font-size: 20pt; font-weight: 700; letter-spacing: 0.04em; line-height: 1.15; }
.company-en { font-size: 10pt; letter-spacing: 0.05em; }

.info-table { width: 100%; margin-top: 4.5mm; border-collapse: collapse; table-layout: fixed;
  border-top: 3px double #000; border-bottom: 3px double #000; }
.info-table th, .info-table td { padding: 2mm 2.5mm; border: 0; text-align: left;
  vertical-align: top; font-size: 10.5pt; line-height: 1.35; }
.info-table th { font-weight: 700; white-space: nowrap; }
.info-table col.info-label { width: 22mm; }
.info-table col.info-label-wide { width: 25mm; }
.info-table col.info-value { width: 57mm; }
.info-table tr + tr th, .info-table tr + tr td { border-top: 1px solid #000; }
.info-table th:nth-child(3), .info-table td:nth-child(3) { border-left: 1px solid #000; }
.project-line { display: flex; gap: 2mm; margin-top: 2mm; padding-bottom: 2mm;
  border-bottom: 1px solid #000; font-size: 11pt; }
.project-label { flex: none; font-weight: 700; }
.project-text { flex: 1; min-height: 1.4em; }

.grid { width: 100%; margin-top: 6mm; border-collapse: collapse; table-layout: fixed; }
.grid th, .grid td { border: 1px solid #000; padding: 1.5mm; vertical-align: top; }
.grid th { padding: 2.2mm 1.5mm; font-size: 10.5pt; font-weight: 700; text-align: center; }
.grid tbody td { height: 60mm; font-size: 10.5pt; }
.grid td.before, .grid td.after { padding: 1mm; }
.grid td img { width: 100%; height: 58mm; object-fit: cover; object-position: center; display: block; margin: auto; }
.index { width: 10mm; text-align: center; }
.before, .after { width: 55mm; }
.remark { width: 58mm; font-size: 10pt; line-height: 1.45; }
.grid tr { page-break-inside: avoid; }
.event-at { margin-bottom: 1.5mm; color: #333; font-size: 9pt; }
.labor { margin-top: 2mm; }

.summary-signature { margin-top: 7mm; page-break-inside: avoid; }
.summary-box { padding: 3.5mm 4mm; border: 1px solid #000; font-size: 11pt; text-align: center; }
.signature { display: flex; flex-direction: column; gap: 2mm; margin-top: 14mm; font-size: 10.5pt; }
.signature-company { font-weight: 700; }
/* 無圖也留 24mm 佔位，橫線與底部標籤不會跳位。 */
.signature-marks { display: flex; align-items: flex-end; gap: 12mm; min-height: 24mm; }
.signature-image { max-width: 55mm; max-height: 24mm; object-fit: contain; }
.chop-image { max-width: 30mm; max-height: 30mm; object-fit: contain; }
.signature-line { width: 55mm; height: 0; margin-top: 3mm; border-bottom: 1px solid #000; }
.page-footer { margin-top: auto; padding-top: 4mm; text-align: center; font-size: 9pt; }

@media print {
  .no-print { display: none; }
  .print-shell { padding: 0; background: #fff; }
  .a4-page { margin: 0; box-shadow: none; }
}
@media screen {
  .a4-page { margin: 12px auto; box-shadow: 0 2px 8px rgba(0, 0, 0, 0.12); }
}
</style>
