<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, reactive, ref, watch } from 'vue'
import { ElLoading, ElMessage, ElMessageBox, type UploadFiles, type UploadInstance, type UploadRequestOptions } from 'element-plus'
import AppIcon from '@/components/AppIcon.vue'
import DictTreeSelect from '@/components/DictTreeSelect.vue'
import { type SysDictDto, type SysDictGroupDto } from '@/api/system'
import { dictText } from '@/utils/dicts'
import { compressStorageImage, superCompressImage, SUPER_RECEIPT_TARGET_BYTES } from '@/utils/imageCompress'
import {
  compressFile,
  deleteFile,
  downloadFile,
  getFileBlob,
  listFiles,
  listStorageTypes,
  uploadFile,
  type FileDto,
} from '@/api/storage'

type ViewMode = 'list' | 'grid'

const dictLoading = ref(false)
const dicts = ref<SysDictDto[]>([])
const dictGroups = ref<SysDictGroupDto[]>([])
const filterType = ref('')
const enabledDicts = computed(() => dicts.value.filter((dict) => dict.enabled))

async function fetchDicts() {
  dictLoading.value = true
  try {
    // 只拿「可以當文件類別」的幾個分組（後端白名單），不再把整份字典拉下來
    const result = await listStorageTypes()
    dicts.value = result.dicts
    dictGroups.value = result.groups
  } catch {
    /* 攔截器已提示 */
  } finally {
    dictLoading.value = false
  }
}

// ---------- 文件 ----------
const fileLoading = ref(false)
const files = ref<FileDto[]>([])
const page = ref(1)
const pageSize = 20
const total = ref(0)
const viewMode = ref<ViewMode>('list')

function formatSize(bytes: number): string {
  if (bytes < 1024) return `${bytes} B`
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`
  return `${(bytes / 1024 / 1024).toFixed(1)} MB`
}

function formatDate(iso: string): string {
  return iso.slice(0, 10)
}

interface FileTypeInfo {
  type: 'image' | 'pdf' | 'doc' | 'sheet' | 'archive' | 'other'
  label: string
  icon: string
}

function fileTypeInfo(contentType: string, name: string): FileTypeInfo {
  if (contentType.startsWith('image/')) return { type: 'image', label: '圖片', icon: 'image' }
  const ext = name.split('.').pop()?.toLowerCase() ?? ''
  if (ext === 'pdf') return { type: 'pdf', label: 'PDF', icon: 'file-text' }
  if (['doc', 'docx'].includes(ext)) return { type: 'doc', label: '文檔', icon: 'file-text' }
  if (['xls', 'xlsx'].includes(ext)) return { type: 'sheet', label: '表格', icon: 'file-text' }
  if (['zip', 'rar', '7z'].includes(ext)) return { type: 'archive', label: '壓縮包', icon: 'hard-drive' }
  return { type: 'other', label: '文件', icon: 'file-text' }
}

async function fetchFiles() {
  fileLoading.value = true
  try {
    const result = await listFiles(filterType.value || undefined, page.value, pageSize)
    files.value = result.items
    total.value = result.total
  } catch {
    /* 攔截器已提示 */
  } finally {
    fileLoading.value = false
  }
}

/** 換頁：縮略圖只留當前頁，順手清掉上一頁的 object URL */
async function changePage(next: number) {
  if (next === page.value) return
  clearThumbs()
  page.value = next
  await fetchFiles()
}

// ---------- 上傳 ----------
const uploadType = ref('')
const uploadDialog = ref(false)
const uploading = ref(false)
const uploadFileList = ref<UploadFiles>([])
const uploadRef = ref<UploadInstance>()

const uploadDisabled = computed(() => !uploadType.value || uploadFileList.value.length === 0)

/** 清空上傳對話框的全部狀態：el-upload 內部列表、受控列表、已選類別 */
function resetUpload() {
  uploadRef.value?.clearFiles()
  uploadFileList.value = []
  uploadType.value = ''
}

function openUpload() {
  if (enabledDicts.value.length === 0) {
    ElMessage.warning('請先到「系統設置 / 系統字典」新增並啟用字典項')
    return
  }
  resetUpload()
  uploadType.value = enabledDicts.value.find((dict) => dict.id === filterType.value)?.id ?? ''
  uploadDialog.value = true
}

function doUpload(_options: UploadRequestOptions) {
  /* 自定義上傳在 confirmUpload 統一處理，不走 el-upload 默認行為 */
}

async function confirmUpload() {
  if (uploadDisabled.value) return
  uploading.value = true
  let ok = 0
  let savedBytes = 0
  const failed: string[] = []
  try {
    for (const f of uploadFileList.value) {
      if (!f.raw) continue
      try {
        const prepared = await prepareUpload(f.raw)
        savedBytes += Math.max(0, f.raw.size - prepared.size)
        await uploadFile(uploadType.value, prepared)
        ok++
      } catch {
        /* 單個失敗繼續後面的；具體原因由攔截器提示 */
        failed.push(f.name)
      }
    }
    if (ok > 0) {
      // 新文件按上傳時間排最前，回到第一頁才看得到
      page.value = 1
      await fetchFiles()
    }

    if (ok > 0 && failed.length === 0) {
      ElMessage.success(`${ok} 個文件上傳成功${compressionNote(savedBytes)}`)
      uploadDialog.value = false
    } else if (ok > 0) {
      ElMessage.warning(`${ok} 個成功，${failed.length} 個失敗：${failed.join('、')}`)
      uploadDialog.value = false
    } else if (failed.length > 0) {
      // 全部失敗：保留對話框與已選文件，方便直接重試
      ElMessage.error(`${failed.length} 個文件上傳失敗：${failed.join('、')}`)
    }
  } finally {
    uploading.value = false
  }
}

/** 照片上傳前先在瀏覽器壓縮；壓縮失敗就原樣傳，交給後端上限兜底。 */
async function prepareUpload(raw: File): Promise<File> {
  try {
    return await compressStorageImage(raw)
  } catch {
    return raw
  }
}

/** 壓縮差額超過 100 KB 才值得報，小圖的差額只會讓人困惑。 */
function compressionNote(saved: number): string {
  return saved >= 100 * 1024 ? `（照片已壓縮，省了 ${formatSize(saved)}）` : ''
}

// ---------- 刪除 / 下載 ----------
async function removeFile(row: FileDto) {
  if (compressing.value) {
    ElMessage.warning('正在壓縮，請稍候再操作')
    return
  }
  await ElMessageBox.confirm(`確定刪除文件「${row.originalName}」嗎？物理文件將一併刪除。`, '危險操作', {
    confirmButtonText: '刪除',
    cancelButtonText: '取消',
    type: 'warning',
    confirmButtonClass: 'el-button--danger',
  })
  try {
    await deleteFile(row.id)
    ElMessage.success('已刪除')
    // 刪掉當前頁最後一筆時退回上一頁，不留空白頁
    if (files.value.length === 1 && page.value > 1) page.value--
    await fetchFiles()
  } catch {
    /* 攔截器已提示 */
  }
}

async function handleDownload(row: FileDto) {
  try {
    await downloadFile(row.id, row.originalName)
  } catch {
    /* 攔截器已提示 */
  }
}

// ---------- 壓縮原圖 ----------
/** 壓縮中鎖住按鈕：同一張圖連點會把已壓過的圖再壓一次，越壓越糊。 */
const compressing = ref(false)

async function compressRow(row: FileDto) {
  // 已經接近目標大小的圖再壓一次只會更糊，直接擋掉
  if (row.sizeBytes <= SUPER_RECEIPT_TARGET_BYTES * 1.15) {
    ElMessage.info('這張已經夠小，不用再壓')
    return
  }
  const group = dicts.value.find((dict) => dict.id === row.type)?.groupName
  const warning =
    group === 'AttendanceCard'
      ? '考勤卡之後重新識別會用這張低清圖，準確度可能下降；已經識別好的資料不受影響。'
      : group === 'AccountingDocumentType'
        ? '如果這張票據還沒識別，壓縮後再識別準確度會下降，建議先在票據頁識別完再壓；已識別的結果不受影響。'
        : '原圖會被低清版替換，無法還原。'
  try {
    await ElMessageBox.confirm(`把「${row.originalName}」壓成約 400 KB 並替換原圖？${warning}`, '壓縮原圖', {
      confirmButtonText: '壓縮',
      cancelButtonText: '取消',
      type: 'warning',
    })
  } catch {
    return
  }

  compressing.value = true
  const loading = ElLoading.service({ lock: true, text: '正在壓縮原圖…', background: 'rgba(15, 23, 42, 0.45)' })
  try {
    const original = await getFileBlob(row.id)
    const compressed = await superCompressImage(original, row.originalName)
    if (compressed.size >= original.size) {
      ElMessage.info('這張已經夠小，不用再壓')
      return
    }
    const updated = await compressFile(row.id, compressed)
    // 縮略圖按 id 快取，內容換了要作廢重取
    const thumbnail = thumbUrls[row.id]
    if (thumbnail) {
      URL.revokeObjectURL(thumbnail)
      delete thumbUrls[row.id]
    }
    ElMessage.success(`已壓縮：${formatSize(original.size)} → ${formatSize(updated.sizeBytes)}`)
    await fetchFiles()
  } catch (exception) {
    // 接口錯誤由攔截器提示；本地壓縮失敗（解碼、仍超標）自己說清楚
    if (!(exception as { isAxiosError?: boolean }).isAxiosError) {
      ElMessage.error(exception instanceof Error ? exception.message : '壓縮失敗')
    }
  } finally {
    compressing.value = false
    loading.close()
  }
}

// ---------- 圖片預覽 ----------
const previewVisible = ref(false)
const previewUrls = ref<string[]>([])
const previewIndex = ref(0)
const previewLoading = ref(false)
const previewFiles = ref<FileDto[]>([])
const previewPlaceholder = 'data:image/gif;base64,R0lGODlhAQABAAD/ACwAAAAAAQABAAACADs='
const previewUrlCache = new Map<string, string>()
const previewRequests = new Map<string, Promise<string | null>>()
let previewSession = 0

const imageFiles = computed(() => files.value.filter((f) => fileTypeInfo(f.contentType, f.originalName).type === 'image'))

async function openPreview(target: FileDto) {
  const images = imageFiles.value
  const targetIndex = images.findIndex((file) => file.id === target.id)
  if (targetIndex < 0) return

  const session = ++previewSession
  previewFiles.value = images
  previewUrls.value = images.map(() => previewPlaceholder)
  previewLoading.value = true
  previewIndex.value = targetIndex
  previewVisible.value = true
  await loadPreviewImage(targetIndex, session, true)
  if (session === previewSession && previewVisible.value) preloadPreviewNeighbors(targetIndex, session)
}

function onPreviewSwitch(index: number) {
  previewIndex.value = index
  void loadPreviewImage(index, previewSession, true).then(() => {
    if (previewVisible.value) preloadPreviewNeighbors(index, previewSession)
  })
}

function previewCacheKey(file: FileDto): string {
  // 按內容（MD5）做快取鍵：上傳已按 MD5 去重，同內容只下載、只快取一份；
  // 歷史資料沒有 MD5 時退回按 id
  return file.md5?.toLowerCase() ?? `id:${file.id}`
}

function preloadPreviewNeighbors(index: number, session: number) {
  for (const adjacentIndex of [index - 1, index + 1]) {
    if (adjacentIndex >= 0 && adjacentIndex < previewFiles.value.length) {
      void loadPreviewImage(adjacentIndex, session)
    }
  }
}

async function loadPreviewImage(index: number, session = previewSession, showLoading = false): Promise<void> {
  const file = previewFiles.value[index]
  if (session !== previewSession || !file) return
  // 該格已就緒（先前載入或預載完成），不必再請求，但要收掉加載態
  if (previewUrls.value[index] !== previewPlaceholder) {
    if (showLoading) previewLoading.value = false
    return
  }

  const cacheKey = previewCacheKey(file)
  const cachedUrl = previewUrlCache.get(cacheKey)
  if (cachedUrl) {
    previewUrls.value[index] = cachedUrl
    if (showLoading) previewLoading.value = false
    return
  }

  if (showLoading) previewLoading.value = true
  let request = previewRequests.get(cacheKey)
  if (!request) {
    const pending = getFileBlob(file.id)
      .then((blob) => {
        const url = URL.createObjectURL(blob)
        if (session !== previewSession || !previewVisible.value) {
          URL.revokeObjectURL(url)
          return null
        }
        previewUrlCache.set(cacheKey, url)
        return url
      })
      .catch(() => null)
      .finally(() => {
        if (previewRequests.get(cacheKey) === pending) previewRequests.delete(cacheKey)
      })
    previewRequests.set(cacheKey, pending)
    request = pending
  }

  const url = await request
  if (session === previewSession && previewVisible.value) {
    if (url) previewUrls.value[index] = url
    else if (showLoading) ElMessage.error('圖片加載失敗')
    if (showLoading && previewIndex.value === index) previewLoading.value = false
  }
}

function closePreview() {
  previewVisible.value = false
  previewSession++
  previewRequests.clear()
  previewLoading.value = false
  previewUrlCache.forEach((url) => URL.revokeObjectURL(url))
  previewUrlCache.clear()
  previewUrls.value = []
  previewFiles.value = []
}

// ---------- 網格視圖縮略圖 ----------
const thumbUrls = reactive<Record<string, string>>({})

watch(
  [viewMode, files],
  async ([mode]) => {
    if (mode !== 'grid') return
    // 僅加載圖片縮略圖
    const pending = files.value.filter(
      (f) => fileTypeInfo(f.contentType, f.originalName).type === 'image' && !thumbUrls[f.id],
    )
    for (const f of pending) {
      try {
        const blob = await getFileBlob(f.id)
        thumbUrls[f.id] = URL.createObjectURL(blob)
      } catch {
        /* 忽略單個失敗 */
      }
    }
  },
  { immediate: true },
)

function clearThumbs() {
  Object.values(thumbUrls).forEach((u) => URL.revokeObjectURL(u))
  Object.keys(thumbUrls).forEach((k) => delete thumbUrls[k])
}

watch(filterType, () => {
  clearThumbs()
  page.value = 1
  fetchFiles()
})

onBeforeUnmount(() => {
  clearThumbs()
  closePreview()
})

onMounted(async () => {
  await fetchDicts()
  await fetchFiles()
})
</script>

<template>
  <div class="storage-view">
    <!-- 頁頭 -->
    <div class="page-header">
      <div>
        <h1 class="page-title">地盤文件</h1>
      </div>
      <el-button type="primary" :disabled="dictLoading" @click="openUpload">
        <el-icon style="margin-right: 6px"><AppIcon name="construction" :size="14" /></el-icon>
        上傳文件
      </el-button>
    </div>

    <!-- 工具欄 -->
    <div class="toolbar mc-card">
      <DictTreeSelect
        v-model="filterType"
        :dicts="dicts"
        :groups="dictGroups"
        allow-disabled
        selectable-groups
        clearable
        placeholder="按文件類別篩選"
        aria-label="文件類別"
        style="width: 600px"
      />

      <div class="toolbar-spacer" />

      <el-radio-group v-model="viewMode" size="default">
        <el-radio-button value="list">列表</el-radio-button>
        <el-radio-button value="grid">網格</el-radio-button>
      </el-radio-group>
    </div>

    <!-- 列表視圖 -->
    <div v-show="viewMode === 'list'" class="mc-card table-card">
      <el-table v-loading="fileLoading" :data="files" stripe>
        <el-table-column label="文件名" min-width="240" show-overflow-tooltip>
          <template #default="{ row }">
            <div class="file-name-cell">
              <AppIcon :name="fileTypeInfo(row.contentType, row.originalName).icon" :size="18" class="file-type-icon" />
              <span>{{ row.originalName }}</span>
            </div>
          </template>
        </el-table-column>
        <el-table-column label="文件類別" min-width="140">
          <template #default="{ row }">{{ dictText(row.type, null, dicts) }}</template>
        </el-table-column>
        <el-table-column label="格式" width="90" align="center">
          <template #default="{ row }">
            <el-tag effect="plain" round>{{ fileTypeInfo(row.contentType, row.originalName).label }}</el-tag>
          </template>
        </el-table-column>
        <el-table-column label="大小" width="100">
          <template #default="{ row }">
            <span class="num">{{ formatSize(row.sizeBytes) }}</span>
          </template>
        </el-table-column>
        <el-table-column label="上傳人" width="110">
          <template #default="{ row }">{{ row.uploaderName ?? '—' }}</template>
        </el-table-column>
        <el-table-column label="上傳時間" width="120">
          <template #default="{ row }">
            <span class="num">{{ formatDate(row.createdAt) }}</span>
          </template>
        </el-table-column>
        <el-table-column label="操作" width="200" align="center">
          <template #default="{ row }">
            <el-button
              v-if="fileTypeInfo(row.contentType, row.originalName).type === 'image'"
              link
              type="primary"
              @click="openPreview(row)"
            >預覽</el-button>
            <el-button
              v-if="fileTypeInfo(row.contentType, row.originalName).type === 'image'"
              link
              type="primary"
              :disabled="compressing"
              @click="compressRow(row)"
            >壓縮</el-button>
            <el-button link type="primary" @click="handleDownload(row)">下載</el-button>
            <el-button link type="danger" :disabled="compressing" @click="removeFile(row)">刪除</el-button>
          </template>
        </el-table-column>
        <template #empty>
          <el-empty description="暫無文件，點擊「上傳文件」歸檔地盤照片" :image-size="72" />
        </template>
      </el-table>
    </div>

    <!-- 網格視圖 -->
    <div v-show="viewMode === 'grid'" v-loading="fileLoading" class="grid-view">
      <template v-if="files.length > 0">
        <div v-for="f in files" :key="f.id" class="file-card mc-card" :class="{ 'is-image': fileTypeInfo(f.contentType, f.originalName).type === 'image' }">
          <div class="card-thumb" @click="fileTypeInfo(f.contentType, f.originalName).type === 'image' && openPreview(f)">
            <template v-if="fileTypeInfo(f.contentType, f.originalName).type === 'image'">
              <img v-if="thumbUrls[f.id]" :src="thumbUrls[f.id]" :alt="f.originalName" />
              <div v-else class="thumb-loading">
                <el-icon class="is-loading"><AppIcon name="refresh-cw" :size="22" /></el-icon>
              </div>
            </template>
            <template v-else>
              <AppIcon :name="fileTypeInfo(f.contentType, f.originalName).icon" :size="40" class="file-big-icon" />
            </template>
          </div>
          <div class="card-body">
            <div class="card-name" :title="f.originalName">{{ f.originalName }}</div>
            <div class="card-meta">
              <span>{{ dictText(f.type, null, dicts) }}</span>
              <span class="dot">·</span>
              <span class="num">{{ formatSize(f.sizeBytes) }}</span>
            </div>
            <div class="card-actions">
              <el-button
                v-if="fileTypeInfo(f.contentType, f.originalName).type === 'image'"
                link
                type="primary"
                :disabled="compressing"
                @click="compressRow(f)"
              >壓縮</el-button>
              <el-button link type="primary" @click="handleDownload(f)">下載</el-button>
              <el-button link type="danger" :disabled="compressing" @click="removeFile(f)">刪除</el-button>
            </div>
          </div>
        </div>
      </template>
      <el-empty v-else description="暫無文件，點擊「上傳文件」歸檔地盤照片" :image-size="72" />
    </div>

    <!-- 分頁：列表和網格共用同一份資料 -->
    <div v-if="total > pageSize" class="pager">
      <el-pagination
        :current-page="page"
        :page-size="pageSize"
        :total="total"
        layout="total, prev, pager, next"
        background
        @current-change="changePage"
      />
    </div>

    <!-- 上傳 -->
    <el-dialog
      v-model="uploadDialog"
      title="上傳文件"
      width="520px"
      :close-on-click-modal="false"
      :close-on-press-escape="!uploading"
      :show-close="!uploading"
      @close="resetUpload"
    >
      <el-form label-position="top">
        <el-form-item label="文件類別" required>
          <!-- 傳全量字典：停用項要留在樹裡當「灰色不可選」，否則上級停用時下級會被當成頂層、結構亂掉 -->
          <DictTreeSelect v-model="uploadType" :dicts="dicts" :groups="dictGroups" placeholder="選擇系統字典項" :disabled="uploading" />
        </el-form-item>
        <el-form-item label="文件">
          <el-upload
            ref="uploadRef"
            v-model:file-list="uploadFileList"
            drag
            multiple
            :auto-upload="false"
            :http-request="doUpload"
            :disabled="uploading"
            accept="image/*,.pdf,.doc,.docx,.xls,.xlsx,.zip"
          >
            <div class="upload-dragger">
              <el-icon :size="28"><AppIcon name="hard-drive" :size="28" /></el-icon>
              <p class="upload-tip">拖拽文件到此處，或點擊選擇</p>
              <p class="upload-sub">支持圖片 / PDF / Office 文檔 / 壓縮包，可多選</p>
            </div>
          </el-upload>
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button :disabled="uploading" @click="uploadDialog = false">取消</el-button>
        <el-button type="primary" :disabled="uploadDisabled" :loading="uploading" @click="confirmUpload">
          上傳（{{ uploadFileList.length }} 個文件）
        </el-button>
      </template>
    </el-dialog>

    <!-- 圖片預覽：全屏 viewer 自行 Teleport 到 body，不能再套 el-dialog -->
    <el-image-viewer
      v-if="previewVisible"
      :url-list="previewUrls"
      :initial-index="previewIndex"
      hide-on-click-modal
      @switch="onPreviewSwitch"
      @close="closePreview"
    >
      <template #default>
        <div v-if="previewLoading" class="preview-loading">
          <el-icon class="is-loading"><AppIcon name="refresh-cw" :size="28" /></el-icon>
        </div>
      </template>
      <template #viewer-error>
        <div class="preview-error">圖片加載失敗</div>
      </template>
    </el-image-viewer>
  </div>
</template>

<style scoped>
.storage-view {
  display: flex;
  flex-direction: column;
  gap: 16px;
}

.page-header {
  display: flex;
  align-items: flex-start;
  justify-content: space-between;
}

.page-title {
  margin: 0 0 4px;
  font-size: 18px;
  font-weight: 500;
}

.page-desc {
  margin: 0;
  color: var(--mc-text-secondary);
}

.toolbar {
  display: flex;
  align-items: center;
  gap: 12px;
  padding: 12px 16px;
}

.toolbar-spacer {
  flex: 1;
}

.table-card {
  padding: 8px 0 0;
}

.file-name-cell {
  display: flex;
  align-items: center;
  gap: 8px;
}

.file-type-icon {
  color: var(--mc-primary);
  flex: none;
}

/* 網格視圖 */
.grid-view {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(200px, 1fr));
  gap: 16px;
}

.pager {
  display: flex;
  justify-content: flex-end;
  margin-top: 12px;
}

.file-card {
  display: flex;
  flex-direction: column;
  overflow: hidden;
  cursor: default;
}

.file-card.is-image .card-thumb {
  cursor: pointer;
}

.card-thumb {
  height: 150px;
  background: var(--mc-bg);
  display: flex;
  align-items: center;
  justify-content: center;
  overflow: hidden;
  position: relative;
}

.card-thumb img {
  width: 100%;
  height: 100%;
  object-fit: cover;
  transition: transform 0.2s ease;
}

.file-card.is-image:hover .card-thumb img {
  transform: scale(1.04);
}

.thumb-loading {
  color: var(--mc-text-secondary);
}

.file-big-icon {
  color: var(--mc-text-secondary);
  opacity: 0.5;
}

.card-body {
  padding: 10px 12px;
  display: flex;
  flex-direction: column;
  gap: 4px;
}

.card-name {
  font-size: 13px;
  font-weight: 500;
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}

.card-meta {
  font-size: 12px;
  color: var(--mc-text-secondary);
  display: flex;
  align-items: center;
  gap: 4px;
}

.card-meta .dot {
  opacity: 0.5;
}

.card-actions {
  display: flex;
  gap: 4px;
  margin-top: 2px;
}

/* 上傳 */
.upload-dragger {
  display: flex;
  flex-direction: column;
  align-items: center;
  padding: 18px 0;
  color: var(--mc-text-secondary);
}

.upload-tip {
  margin: 10px 0 0;
  color: var(--mc-text);
  font-size: 14px;
}

.upload-sub {
  margin: 4px 0 0;
  font-size: 12px;
}

/* 預覽：viewer 已自行全屏（Teleport 到 body），這裡只放加載態 */
.preview-loading {
  position: absolute;
  inset: 0;
  z-index: 2;
  display: flex;
  align-items: center;
  justify-content: center;
  color: #fff;
  pointer-events: none;
}

.preview-error {
  color: #fff;
  font-size: 14px;
}
</style>
