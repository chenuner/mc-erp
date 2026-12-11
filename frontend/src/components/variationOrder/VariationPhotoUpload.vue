<script setup lang="ts">
import { computed, ref } from 'vue'
import { ElMessage } from 'element-plus'
import AppIcon from '@/components/AppIcon.vue'
import PhotoThumb from '@/components/variationOrder/PhotoThumb.vue'
import { uploadFile } from '@/api/storage'
import { compressImage, jpegFileName, MAX_UPLOAD_BYTES } from '@/utils/imageCompress'

/**
 * 變更單據的單張照片上傳：選檔／拖放 → 前端壓縮成 JPEG（≤4 MB、長邊 2560）→ 上傳 storage。
 * 只負責上傳與預覽；「移除」只清空 fileId，不刪 storage，取消時由表單統一清理本次新上傳的檔案。
 */
const props = withDefaults(defineProps<{ photoTypeId: string; label: string; disabled?: boolean }>(), {
  disabled: false,
})
const model = defineModel<string | null>({ default: null })
const uploading = defineModel<boolean>('uploading', { default: false })
const emit = defineEmits<{ uploaded: [id: string] }>()

const inputRef = ref<HTMLInputElement>()
const dragging = ref(false)
const missingType = computed(() => !props.photoTypeId)
/** 父層保存／關閉期間也一併鎖住，避免 late upload 變成沒人追蹤的孤兒檔。 */
const blocked = computed(() => props.disabled || uploading.value || missingType.value)

function pick() {
  if (blocked.value) return
  inputRef.value?.click()
}

function remove() {
  if (blocked.value) return
  model.value = null
}

async function upload(file: File) {
  if (missingType.value) {
    ElMessage.warning('請先在系統字典配置變更單據照片類別')
    return
  }
  if (!['image/jpeg', 'image/png'].includes(file.type)) {
    ElMessage.warning('只支援 JPEG / PNG 圖片')
    return
  }
  if (file.size <= 0) {
    ElMessage.warning('圖片檔案是空的，請重新選擇')
    return
  }
  uploading.value = true
  try {
    const result = await compressImage(file, {
      targetBytes: MAX_UPLOAD_BYTES,
      minQuality: 0.7,
      maxEdge: 2560,
    })
    const compressed = new File([result.blob], jpegFileName(file.name), {
      type: 'image/jpeg',
      lastModified: Date.now(),
    })
    const uploaded = await uploadFile(props.photoTypeId, compressed)
    model.value = uploaded.id
    emit('uploaded', uploaded.id)
  } catch (exception) {
    ElMessage.error(exception instanceof Error ? exception.message : '上傳失敗，請重試')
  } finally {
    uploading.value = false
  }
}

async function choose(event: Event) {
  const input = event.target as HTMLInputElement
  const file = input.files?.[0]
  // 先清空，選同一張圖也能再次觸發 change
  input.value = ''
  if (blocked.value) return
  if (file) await upload(file)
}

function onDragOver() {
  if (blocked.value) return
  dragging.value = true
}

function onDragLeave() {
  dragging.value = false
}

async function onDrop(event: DragEvent) {
  dragging.value = false
  if (blocked.value) return
  const file = event.dataTransfer?.files?.[0]
  if (file) await upload(file)
}
</script>

<template>
  <div class="photo-upload" :class="{ 'is-disabled': blocked, 'is-dragging': dragging }"
    @dragover.prevent="onDragOver" @dragleave="onDragLeave" @drop.prevent="onDrop">
    <div class="photo-upload-head">
      <span class="photo-upload-label">{{ label }}</span>
      <el-button v-if="model" size="small" text type="danger" :disabled="blocked" @click="remove">移除</el-button>
    </div>
    <div v-loading="uploading" class="photo-upload-preview" @click="pick">
      <PhotoThumb v-if="model" :file-id="model" :alt="`${label} 照片`" large />
      <div v-else class="photo-upload-empty">
        <AppIcon name="image" :size="28" />
        <span>{{ missingType ? '未配置照片類別' : '點擊或拖放照片' }}</span>
      </div>
    </div>
    <div class="photo-upload-actions">
      <el-button size="small" :loading="uploading" :disabled="blocked" @click.stop="pick">
        <AppIcon v-if="!uploading" name="image" :size="14" />{{ model ? '更換照片' : '上傳照片' }}
      </el-button>
    </div>
    <p v-if="missingType" class="photo-upload-hint">請先在系統字典配置變更單據照片類別</p>
    <input ref="inputRef" class="file-input" type="file" accept="image/jpeg,image/png" @change="choose" />
  </div>
</template>

<style scoped>
.photo-upload { display: flex; flex-direction: column; gap: 8px; min-width: 0; padding: 12px;
  border: 1px dashed var(--el-border-color); border-radius: var(--el-border-radius-base);
  background: var(--el-fill-color-lighter); transition: border-color 0.2s, background-color 0.2s; }
.photo-upload.is-dragging { border-color: var(--el-color-primary); background: var(--el-color-primary-light-9); }
.photo-upload.is-disabled { opacity: 0.7; }
.photo-upload-head { display: flex; align-items: center; justify-content: space-between; gap: 8px; }
.photo-upload-label { font-size: 13px; font-weight: 500; color: var(--el-text-color-secondary); }
.photo-upload-preview { display: flex; align-items: center; justify-content: center; min-height: 120px; cursor: pointer; }
.photo-upload.is-disabled .photo-upload-preview { cursor: not-allowed; }
.photo-upload-preview :deep(.photo-thumb) { max-width: 100%; }
.photo-upload-empty { width: 100%; min-height: 120px; display: flex; flex-direction: column; align-items: center;
  justify-content: center; gap: 6px; font-size: 12px; color: var(--el-text-color-secondary); }
.photo-upload-actions { display: flex; justify-content: center; }
.photo-upload-hint { margin: 0; font-size: 12px; line-height: 1.5; color: var(--el-color-warning); }
.file-input { display: none; }
</style>
