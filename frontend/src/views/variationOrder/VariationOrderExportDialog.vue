<script setup lang="ts">
import { nextTick, reactive, ref, watch } from 'vue'
import { useRouter } from 'vue-router'
import { ElMessage, type FormInstance, type FormRules } from 'element-plus'
import DictTreeSelect from '@/components/DictTreeSelect.vue'
import type { SysDictDto } from '@/api/system'
import { listVariationOrders, type VariationOrderQuery } from '@/api/variationOrder'
import { dictPath } from '@/utils/dicts'
import { addDays, dayStartIso } from '@/utils/variationOrderPrint'

/**
 * 匯出對話框：先同步開空白分頁（避免彈出視窗被攔截），確認有資料後才把分頁導向列印頁。
 * 地盤必填；日期範圍可空，空就不帶 startAt / endAt。
 */
const props = defineProps<{
  siteCategories: SysDictDto[]
  initialSiteCategoryId: string
  initialStartAt: string
  initialEndAt: string
}>()
const visible = defineModel<boolean>()
const router = useRouter()

const formRef = ref<FormInstance>()
const generating = ref(false)
/** 手動改過 Project 後，切換地盤不再覆蓋。 */
const projectTouched = ref(false)

const form = reactive({
  siteCategoryId: '',
  dates: null as [string, string] | null,
  to: '',
  attn: '',
  ref: '',
  date: null as string | null,
  project: '',
})

const rules: FormRules = {
  siteCategoryId: [{ required: true, message: '請選擇地盤', trigger: 'change' }],
}

function pad2(value: number): string {
  return String(value).padStart(2, '0')
}

/** 本地今天，不能用 toISOString（UTC 會差一天）。 */
function currentDate(): string {
  const now = new Date()
  return `${now.getFullYear()}-${pad2(now.getMonth() + 1)}-${pad2(now.getDate())}`
}

function projectFor(siteCategoryId: string): string {
  const dict = props.siteCategories.find((item) => item.id === siteCategoryId)
  return dict ? dictPath(dict, props.siteCategories) : ''
}

watch(() => form.siteCategoryId, (id) => {
  if (projectTouched.value) return
  form.project = projectFor(id)
})

watch(visible, (open) => {
  if (!open) return
  const today = currentDate()
  projectTouched.value = false
  generating.value = false
  form.siteCategoryId = props.initialSiteCategoryId
  form.dates = props.initialStartAt && props.initialEndAt
    ? [props.initialStartAt, props.initialEndAt]
    : null
  form.to = ''
  form.attn = ''
  form.ref = `HKU-VO-${today.replace(/-/g, '')}`
  form.date = today
  form.project = projectFor(form.siteCategoryId)
  void nextTick(() => formRef.value?.clearValidate())
})

/** 表頭 query：空字串不帶，避免網址出現一堆 `to=`。 */
function putHeader(query: Record<string, string>, key: string, value: string | null) {
  const text = (value ?? '').trim()
  if (text) query[key] = text
}

async function generate() {
  if (!form.siteCategoryId) {
    void formRef.value?.validateField('siteCategoryId').catch(() => {})
    return
  }
  const win = window.open('', '_blank')
  if (!win) {
    ElMessage.warning('瀏覽器攔截了彈出視窗，請允許後重試')
    return
  }
  generating.value = true
  try {
    const range = form.dates
    const query: VariationOrderQuery = {
      siteCategoryId: form.siteCategoryId,
      startAt: range?.[0] ? dayStartIso(range[0]) : undefined,
      endAt: range?.[1] ? dayStartIso(addDays(range[1], 1)) : undefined,
    }
    const result = await listVariationOrders(query, 1, 1)
    if (result.total === 0) {
      win.close()
      ElMessage.warning('沒有資料')
      return
    }
    const printQuery: Record<string, string> = { siteCategoryId: form.siteCategoryId }
    putHeader(printQuery, 'to', form.to)
    putHeader(printQuery, 'attn', form.attn)
    putHeader(printQuery, 'ref', form.ref)
    putHeader(printQuery, 'date', form.date)
    putHeader(printQuery, 'project', form.project)
    if (query.startAt) printQuery.startAt = query.startAt
    if (query.endAt) printQuery.endAt = query.endAt
    win.location.href = router.resolve({ name: 'variation-order-print', query: printQuery }).href
    visible.value = false
  } catch {
    win.close()
  } finally {
    generating.value = false
  }
}
</script>

<template>
  <el-dialog v-model="visible" title="匯出變更單據 PDF" width="min(720px, calc(100vw - 32px))"
    :show-close="!generating" :close-on-click-modal="!generating" :close-on-press-escape="!generating">
    <el-form ref="formRef" :model="form" :rules="rules" label-position="top" :disabled="generating">
      <el-form-item label="地盤" prop="siteCategoryId">
        <DictTreeSelect v-model="form.siteCategoryId" :dicts="siteCategories" placeholder="請選擇地盤" />
      </el-form-item>
      <el-form-item label="事件日期範圍（可選）">
        <el-date-picker v-model="form.dates" type="daterange" value-format="YYYY-MM-DD"
          start-placeholder="開始日期" end-placeholder="結束日期" />
      </el-form-item>
      <div class="header-grid">
        <el-form-item label="To">
          <el-input v-model="form.to" placeholder="可留空" />
        </el-form-item>
        <el-form-item label="Attn">
          <el-input v-model="form.attn" placeholder="可留空" />
        </el-form-item>
        <el-form-item label="Ref. No.">
          <el-input v-model="form.ref" placeholder="可留空" />
        </el-form-item>
        <el-form-item label="Date">
          <el-date-picker v-model="form.date" type="date" value-format="YYYY-MM-DD" placeholder="可留空" />
        </el-form-item>
      </div>
      <el-form-item label="Project">
        <el-input v-model="form.project" placeholder="跟隨地盤，可手動修改" @input="projectTouched = true" />
      </el-form-item>
    </el-form>
    <template #footer>
      <el-button :disabled="generating" @click="visible = false">取消</el-button>
      <el-button type="primary" :loading="generating" @click="generate">生成 PDF</el-button>
    </template>
  </el-dialog>
</template>

<style scoped>
.header-grid { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 0 16px; }
:deep(.el-date-editor) { width: 100%; }
@media (max-width: 700px) {
  .header-grid { grid-template-columns: minmax(0, 1fr); }
}
</style>
