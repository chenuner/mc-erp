<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { ElMessage } from 'element-plus'
import AppIcon from '@/components/AppIcon.vue'
import { getFileBlob } from '@/api/storage'
import { uploadDocumentAsset } from '@/utils/documentSettings'
import { compressStorageImage, MAX_UPLOAD_BYTES } from '@/utils/imageCompress'

/**
 * 共用設定的單張圖片設定：預覽現有圖 → 選圖 → 超過 4MB 才壓縮 → 上傳 SystemDocumentAsset。
 * 「移除」只清空設定值（emit null），不刪 storage；保存時由後端處理換圖清理。
 */
const props = withDefaults(
  defineProps<{
    /** API 回傳的 SystemDocumentAsset 字典項 id；null 代表字典缺類別，只停用上傳。 */
    fileTypeId: string | null
    label: string
    /** 父層保存中：整組鎖住，免得保存後的重新載入蓋掉這次上傳／移除的結果。 */
    disabled?: boolean
  }>(),
  { disabled: false },
)
const model = defineModel<string | null>({ default: null })
/** 上傳中回報父層（v-model:busy），讓圖片未落地前父層不准保存。 */
const busy = defineModel<boolean>('busy', { default: false })

const MISSING_TYPE_HINT = '字典缺少對應檔案類別，請先修系統字典'

const inputRef = ref<HTMLInputElement>()
const previewUrl = ref('')
const previewFailed = ref(false)
const previewLoading = ref(false)

const missingType = computed(() => !props.fileTypeId)
// 字典缺類別只擋上傳；「移除」只受上傳中／保存中限制，壞字典不該卡住清掉現有圖。
const uploadBlocked = computed(() => props.disabled || busy.value || missingType.value)
const removeBlocked = computed(() => props.disabled || busy.value)

// 預覽：id 變化就重新取 blob；舊 object URL 立即釋放，避免快速換圖時泄漏。
let seq = 0
let disposed = false
function revokePreview() {
  if (previewUrl.value) URL.revokeObjectURL(previewUrl.value)
  previewUrl.value = ''
}
watch(
  () => model.value,
  async (id) => {
    const mine = ++seq
    revokePreview()
    previewFailed.value = false
    if (!id) {
      previewLoading.value = false
      return
    }
    previewLoading.value = true
    try {
      const blob = await getFileBlob(id)
      if (disposed || mine !== seq) return
      previewUrl.value = URL.createObjectURL(blob)
    } catch {
      if (disposed || mine !== seq) return
      previewFailed.value = true
    } finally {
      if (!disposed && mine === seq) previewLoading.value = false
    }
  },
  { immediate: true },
)
onBeforeUnmount(() => {
  disposed = true
  seq++
  revokePreview()
  // 卸載時把父層的忙碌狀態收回去，否則保存鍵會一直鎖著。
  if (busy.value) busy.value = false
})

function pick() {
  if (uploadBlocked.value) return
  inputRef.value?.click()
}

function remove() {
  if (removeBlocked.value) return
  model.value = null
}

async function choose(event: Event) {
  const input = event.target as HTMLInputElement
  const file = input.files?.[0]
  // 先清空，選同一張圖也能再次觸發 change
  input.value = ''
  if (!file || uploadBlocked.value) return
  const typeId = props.fileTypeId
  if (!typeId) {
    ElMessage.warning(MISSING_TYPE_HINT)
    return
  }
  if (!file.type.startsWith('image/')) {
    ElMessage.warning('只支援圖片檔案')
    return
  }
  busy.value = true
  try {
    // 4MB 是後端單圖上限：先壓縮，壓完仍超標就不上傳。
    const target = file.size > MAX_UPLOAD_BYTES ? await compressStorageImage(file) : file
    if (target.size > MAX_UPLOAD_BYTES) {
      ElMessage.error('圖片超過 4MB，壓縮後仍過大，請換一張')
      return
    }
    model.value = await uploadDocumentAsset(typeId, target)
  } catch (exception) {
    ElMessage.error(exception instanceof Error ? exception.message : '上傳失敗，請重試')
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <div class="asset-upload" :class="{ 'is-disabled': uploadBlocked }">
    <div class="asset-head">
      <span class="asset-label">{{ label }}</span>
      <el-button v-if="model" size="small" text type="danger" :disabled="removeBlocked" @click="remove">
        移除
      </el-button>
    </div>
    <div v-loading="previewLoading" class="asset-preview">
      <img v-if="previewUrl" :src="previewUrl" :alt="`${label}預覽`" />
      <span v-else-if="previewFailed" class="asset-empty">圖片載入失敗</span>
      <span v-else class="asset-empty">
        <AppIcon name="image" :size="24" />
        尚未設定
      </span>
    </div>
    <div class="asset-actions">
      <el-button size="small" :loading="busy" :disabled="uploadBlocked" @click="pick">
        <AppIcon v-if="!busy" name="image" :size="14" />{{ model ? '更換圖片' : '上傳圖片' }}
      </el-button>
    </div>
    <p v-if="missingType" class="asset-hint">{{ MISSING_TYPE_HINT }}</p>
    <input ref="inputRef" class="file-input" type="file" accept="image/*" @change="choose" />
  </div>
</template>

<style scoped>
.asset-upload {
  display: flex;
  flex-direction: column;
  gap: 8px;
  min-width: 0;
  padding: 12px;
  border: 1px dashed var(--el-border-color);
  border-radius: var(--el-border-radius-base);
  background: var(--el-fill-color-lighter);
  transition: border-color 0.2s ease, background-color 0.2s ease;
}
.asset-upload.is-disabled {
  opacity: 0.7;
}
.asset-head {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 8px;
}
.asset-label {
  font-size: 13px;
  font-weight: 500;
  color: var(--el-text-color-secondary);
}
.asset-preview {
  display: flex;
  align-items: center;
  justify-content: center;
  min-height: 120px;
  overflow: hidden;
  border-radius: 4px;
  background: #fff;
}
.asset-preview img {
  max-width: 100%;
  max-height: 180px;
  object-fit: contain;
}
.asset-empty {
  display: flex;
  flex-direction: column;
  align-items: center;
  gap: 6px;
  font-size: 12px;
  color: var(--el-text-color-secondary);
}
.asset-actions {
  display: flex;
  justify-content: center;
}
.asset-hint {
  margin: 0;
  font-size: 12px;
  line-height: 1.5;
  color: var(--el-color-warning);
}
.file-input {
  display: none;
}
</style>
