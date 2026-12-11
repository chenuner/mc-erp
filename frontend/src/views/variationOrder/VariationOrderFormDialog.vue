<script setup lang="ts">
import { computed, nextTick, reactive, ref, watch } from 'vue'
import { ElMessage, type FormInstance, type FormRules } from 'element-plus'
import DictTreeSelect from '@/components/DictTreeSelect.vue'
import VariationPhotoUpload from '@/components/variationOrder/VariationPhotoUpload.vue'
import { deleteFile } from '@/api/storage'
import type { SysDictDto } from '@/api/system'
import { createVariationOrder, updateVariationOrder, type VariationOrderDto } from '@/api/variationOrder'

/**
 * 變更單據新增／編輯對話框。
 * 校驗只有「地盤必填」；事件時間、照片、備註、工數全部可空。
 * 本次新上傳但最後沒保存的照片檔案（包括上傳後又移除、取消整個對話框）都要刪掉，避免 storage 留下孤兒。
 */
const props = defineProps<{
  order: VariationOrderDto | null
  siteCategories: SysDictDto[]
  photoTypeId: string
}>()
const visible = defineModel<boolean>({ default: false })
const emit = defineEmits<{ saved: [] }>()

const formRef = ref<FormInstance>()
const saving = ref(false)
const beforeUploading = ref(false)
const afterUploading = ref(false)
const uploading = computed(() => beforeUploading.value || afterUploading.value)
/** 保存或任一照片上傳中：鎖住對話框關閉與兩個上傳元件。 */
const busy = computed(() => saving.value || uploading.value)
/** 本次對話框內新上傳的 fileId；保存成功或取消時按最終引用情況清理。 */
const newPhotoIds = new Set<string>()
let savedOnce = false

const form = reactive({
  siteCategoryDictId: '',
  eventAt: null as string | null,
  beforePhotoId: null as string | null,
  afterPhotoId: null as string | null,
  remark: '',
  laborDays: null as number | null,
})

const rules: FormRules = {
  siteCategoryDictId: [{ required: true, message: '請選擇地盤', trigger: 'change' }],
}

/** 後端時間（ISO/UTC）轉成本地 datetime 輸入框的字串，避免 `<input>` 顯示時區偏移。 */
function toLocalInput(value: string | null): string | null {
  if (!value) return null
  const date = new Date(value)
  const pad = (n: number) => String(n).padStart(2, '0')
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}T${pad(date.getHours())}:${pad(date.getMinutes())}:${pad(date.getSeconds())}`
}

/** 本地 datetime 輸入框的字串轉 ISO；空值存 null。 */
function toIso(value: string | null): string | null {
  return value ? new Date(value).toISOString() : null
}

function fill(order: VariationOrderDto) {
  Object.assign(form, {
    siteCategoryDictId: order.siteCategoryDictId,
    eventAt: toLocalInput(order.eventAt),
    beforePhotoId: order.beforePhotoId,
    afterPhotoId: order.afterPhotoId,
    remark: order.remark ?? '',
    laborDays: order.laborDays,
  })
}

function resetForm() {
  Object.assign(form, {
    siteCategoryDictId: '',
    eventAt: toLocalInput(new Date().toISOString()),
    beforePhotoId: null,
    afterPhotoId: null,
    remark: '',
    laborDays: null,
  })
}

watch(visible, (open) => {
  if (!open) return
  savedOnce = false
  newPhotoIds.clear()
  beforeUploading.value = false
  afterUploading.value = false
  saving.value = false
  if (props.order) fill(props.order)
  else resetForm()
  nextTick(() => formRef.value?.clearValidate())
})

/** 上傳完成當下對話框可能已保存／關閉（late upload），這種檔案直接刪掉，不進清理清單。 */
function onUploaded(id: string) {
  if (savedOnce || !visible.value) {
    deleteFile(id).catch(() => {})
    return
  }
  newPhotoIds.add(id)
}

/** 關閉後清理：保存過就只清空記錄；取消則刪掉本次新上傳、且不是原有照片的檔案。 */
function cleanupNewPhotos() {
  if (!savedOnce) {
    const keep = new Set([props.order?.beforePhotoId, props.order?.afterPhotoId])
    for (const id of newPhotoIds) {
      if (!keep.has(id)) deleteFile(id).catch(() => {})
    }
  }
  newPhotoIds.clear()
}

async function save() {
  if (!await formRef.value?.validate().catch(() => false)) return
  if (saving.value) return
  saving.value = true
  try {
    const payload = {
      siteCategoryDictId: form.siteCategoryDictId,
      eventAt: toIso(form.eventAt),
      beforeAt: props.order?.beforeAt ?? null,
      afterAt: props.order?.afterAt ?? null,
      beforePhotoId: form.beforePhotoId,
      afterPhotoId: form.afterPhotoId,
      remark: form.remark.trim() || null,
      laborDays: form.laborDays,
    }
    if (props.order) {
      await updateVariationOrder(props.order.id, { ...payload, version: props.order.version })
    } else {
      await createVariationOrder(payload)
    }
    savedOnce = true
    // 上傳後又在表單裡移除的照片：保存成功後就沒人引用，直接刪掉
    for (const id of newPhotoIds) {
      if (id !== payload.beforePhotoId && id !== payload.afterPhotoId) deleteFile(id).catch(() => {})
    }
    newPhotoIds.clear()
    ElMessage.success(props.order ? '變更單據已更新' : '變更單據已新增')
    emit('saved')
    visible.value = false
  } catch { /* 已由攔截器提示，保留表單與圖片 */ }
  finally { saving.value = false }
}
</script>

<template>
  <el-dialog v-model="visible" :title="order ? '編輯變更單據' : '新增變更單據'"
    width="min(720px, calc(100vw - 32px))" :show-close="!busy" :close-on-click-modal="!busy"
    :close-on-press-escape="!busy" @closed="cleanupNewPhotos">
    <el-form ref="formRef" :model="form" :rules="rules" label-position="top" :disabled="saving">
      <el-form-item label="地盤" prop="siteCategoryDictId">
        <DictTreeSelect v-model="form.siteCategoryDictId" :dicts="siteCategories" placeholder="請選擇地盤" />
      </el-form-item>
      <el-form-item label="事件時間">
        <el-date-picker v-model="form.eventAt" type="datetime" value-format="YYYY-MM-DDTHH:mm:ss"
          placeholder="可留空" />
      </el-form-item>
      <div class="photo-pair">
        <VariationPhotoUpload v-model="form.beforePhotoId" v-model:uploading="beforeUploading"
          label="Before" :photo-type-id="photoTypeId" :disabled="busy || !visible" @uploaded="onUploaded" />
        <VariationPhotoUpload v-model="form.afterPhotoId" v-model:uploading="afterUploading"
          label="After" :photo-type-id="photoTypeId" :disabled="busy || !visible" @uploaded="onUploaded" />
      </div>
      <el-form-item label="備註">
        <el-input v-model="form.remark" type="textarea" maxlength="2000" show-word-limit :rows="3"
          placeholder="可留空" />
      </el-form-item>
      <el-form-item label="工數">
        <el-input-number v-model="form.laborDays" :min="0" :precision="0" :controls="false"
          placeholder="可留空" />
      </el-form-item>
    </el-form>
    <template #footer>
      <el-button :disabled="busy" @click="visible = false">取消</el-button>
      <el-button type="primary" :loading="saving" :disabled="uploading" @click="save">保存</el-button>
    </template>
  </el-dialog>
</template>

<style scoped>
.photo-pair { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 16px; margin-bottom: 18px; }
:deep(.el-date-editor), :deep(.el-input-number) { width: 100%; }
@media (max-width: 700px) {
  .photo-pair { grid-template-columns: minmax(0, 1fr); }
}
</style>
