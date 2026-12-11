<script setup lang="ts">
import { computed, onMounted, reactive, ref } from 'vue'
import { ElMessage, ElMessageBox } from 'element-plus'
import AppIcon from '@/components/AppIcon.vue'
import DictTreeSelect from '@/components/DictTreeSelect.vue'
import PhotoThumb from '@/components/variationOrder/PhotoThumb.vue'
import VariationOrderFormDialog from '@/views/variationOrder/VariationOrderFormDialog.vue'
import VariationOrderExportDialog from '@/views/variationOrder/VariationOrderExportDialog.vue'
import { listSysDictsByGroup, type SysDictDto } from '@/api/system'
import {
  listVariationOrders,
  getVariationOrder,
  deleteVariationOrder,
  type VariationOrderListDto,
  type VariationOrderDto,
  type VariationOrderQuery,
} from '@/api/variationOrder'
import { useAuthStore } from '@/stores/auth'
import { addDays, dayStartIso, formatDateTime } from '@/utils/variationOrderPrint'

const auth = useAuthStore()
const isAdmin = computed(() => auth.roles.includes('Admin'))
const loading = ref(false)
const busy = ref(false)
const rows = ref<VariationOrderListDto[]>([])
const total = ref(0)
const page = ref(1)
const pageSize = ref(20)
const siteCategories = ref<SysDictDto[]>([])
const filter = reactive({ siteCategoryId: '' })
const dates = ref<[string, string] | null>(null)
const selected = ref<VariationOrderDto | null>(null)
const detailVisible = ref(false)
const detailLoading = ref(false)
const formVisible = ref(false)
const formOrder = ref<VariationOrderDto | null>(null)
const exportVisible = ref(false)
/** `AccountingVariationOrder` 分組的 `photo` 字典 id；找不到時上傳元件顯示提示。 */
const photoTypeId = ref('')

function query(): VariationOrderQuery {
  return {
    siteCategoryId: filter.siteCategoryId || undefined,
    startAt: dates.value?.[0] ? dayStartIso(dates.value[0]) : undefined,
    endAt: dates.value?.[1] ? dayStartIso(addDays(dates.value[1], 1)) : undefined,
  }
}

async function load(reset = false) {
  if (reset) page.value = 1
  loading.value = true
  try {
    const result = await listVariationOrders(query(), page.value, pageSize.value)
    rows.value = result.items
    total.value = result.total
  } catch { /* 已由攔截器提示 */ }
  finally { loading.value = false }
}

function reset() {
  filter.siteCategoryId = ''
  dates.value = null
  load(true)
}

async function openDetail(row: VariationOrderListDto) {
  selected.value = null
  detailVisible.value = true
  detailLoading.value = true
  try {
    selected.value = await getVariationOrder(row.id)
  } catch {
    detailVisible.value = false
  } finally { detailLoading.value = false }
}

function openCreate() {
  formOrder.value = null
  formVisible.value = true
}

/** 編輯要先取詳情：列表不含 beforeAt / afterAt，PUT 時要原樣帶回。 */
async function openEdit(row: VariationOrderListDto) {
  busy.value = true
  try {
    formOrder.value = await getVariationOrder(row.id)
    formVisible.value = true
  } catch { /* 已由攔截器提示 */ }
  finally { busy.value = false }
}

async function removeOrder(row: VariationOrderListDto) {
  const name = row.sitePath || '此地盤'
  try {
    await ElMessageBox.confirm(`刪除「${name}」的變更單據？照片會一併刪除，無法復原。`, '刪除變更單據',
      { type: 'warning', confirmButtonText: '刪除', cancelButtonText: '取消', confirmButtonClass: 'el-button--danger' })
  } catch { return }
  busy.value = true
  try {
    await deleteVariationOrder(row.id)
    if (selected.value?.id === row.id) detailVisible.value = false
    ElMessage.success('變更單據已刪除')
    await load()
  } catch { /* 已由攔截器提示 */ }
  finally { busy.value = false }
}

onMounted(async () => {
  if (!isAdmin.value) return
  try {
    const [categories, variationDicts] = await Promise.all([
      listSysDictsByGroup('AccountingSiteCategory'),
      listSysDictsByGroup('AccountingVariationOrder'),
    ])
    siteCategories.value = categories
    photoTypeId.value = variationDicts.find(dict => dict.value === 'photo')?.id ?? ''
  } catch { /* 已由攔截器提示 */ }
  await load()
})
</script>

<template>
  <el-result v-if="!isAdmin" icon="warning" title="僅管理員可存取變更單據" />
  <div v-else class="variation-order-view">
    <header class="page-header">
      <h1 class="page-title">變更單據</h1>
      <div class="page-actions">
        <el-button :disabled="busy || loading" @click="exportVisible = true">
          <AppIcon name="download" :size="16" />導出 PDF
        </el-button>
        <el-button type="primary" :disabled="busy || loading" @click="openCreate">
          <AppIcon name="plus" :size="16" />新增
        </el-button>
      </div>
    </header>

    <el-form class="filters" label-position="top" @submit.prevent="load(true)">
      <el-form-item label="地盤">
        <DictTreeSelect v-model="filter.siteCategoryId" :dicts="siteCategories" clearable placeholder="全部地盤" />
      </el-form-item>
      <el-form-item label="事件日期">
        <el-date-picker v-model="dates" type="daterange" value-format="YYYY-MM-DD"
          start-placeholder="開始日期" end-placeholder="結束日期" />
      </el-form-item>
      <div class="filter-actions">
        <el-button type="primary" native-type="submit" :loading="loading">查詢</el-button>
        <el-button :disabled="loading" @click="reset">重置</el-button>
      </div>
    </el-form>

    <section class="results">
      <div class="result-heading">
        <span>{{ total }} 張變更單據</span>
        <el-button text :disabled="busy || loading" @click="load()">
          <AppIcon name="refresh-cw" :size="16" />刷新
        </el-button>
      </div>
      <el-table v-loading="loading" :data="rows" stripe max-height="600"
        empty-text="沒有符合條件的變更單據" row-key="id">
        <el-table-column label="序號" width="64" align="center">
          <template #default="{ $index }">{{ (page - 1) * pageSize + $index + 1 }}</template>
        </el-table-column>
        <el-table-column label="地盤" min-width="180" show-overflow-tooltip>
          <template #default="{ row }">{{ row.sitePath || '—' }}</template>
        </el-table-column>
        <el-table-column label="事件時間" width="180">
          <template #default="{ row }">{{ formatDateTime(row.eventAt) }}</template>
        </el-table-column>
        <el-table-column label="Before" width="92" align="center">
          <template #default="{ row }"><PhotoThumb :file-id="row.beforePhotoId" alt="Before 照片" /></template>
        </el-table-column>
        <el-table-column label="After" width="92" align="center">
          <template #default="{ row }"><PhotoThumb :file-id="row.afterPhotoId" alt="After 照片" /></template>
        </el-table-column>
        <el-table-column label="備註" min-width="200" show-overflow-tooltip>
          <template #default="{ row }">{{ row.remark || '—' }}</template>
        </el-table-column>
        <el-table-column label="工數" width="90" align="right">
          <template #default="{ row }">{{ row.laborDays ?? '—' }}</template>
        </el-table-column>
        <el-table-column label="操作" width="190" fixed="right">
          <template #default="{ row }">
            <el-button link type="primary" :disabled="busy" @click="openDetail(row)">詳情</el-button>
            <el-button link type="primary" :disabled="busy" @click="openEdit(row)">編輯</el-button>
            <el-button link type="danger" :disabled="busy" @click="removeOrder(row)">刪除</el-button>
          </template>
        </el-table-column>
      </el-table>
      <el-pagination v-model:current-page="page" :page-size="pageSize" :total="total"
        layout="prev, pager, next" @current-change="load()" />
    </section>

    <el-dialog v-model="detailVisible" title="變更單據詳情" width="min(680px, calc(100vw - 32px))">
      <div v-loading="detailLoading" class="detail-body">
        <template v-if="selected">
          <div class="photo-pair">
            <div class="photo-block">
              <span class="photo-label">Before</span>
              <PhotoThumb :file-id="selected.beforePhotoId" alt="Before 照片" large />
            </div>
            <div class="photo-block">
              <span class="photo-label">After</span>
              <PhotoThumb :file-id="selected.afterPhotoId" alt="After 照片" large />
            </div>
          </div>
          <el-descriptions :column="1" border>
            <el-descriptions-item label="地盤">{{ selected.sitePath || '—' }}</el-descriptions-item>
            <el-descriptions-item label="事件時間">{{ formatDateTime(selected.eventAt) }}</el-descriptions-item>
            <el-descriptions-item label="備註">{{ selected.remark || '—' }}</el-descriptions-item>
            <el-descriptions-item label="工數">{{ selected.laborDays ?? '—' }}</el-descriptions-item>
            <el-descriptions-item label="建立時間">{{ formatDateTime(selected.createdAt) }}</el-descriptions-item>
          </el-descriptions>
        </template>
      </div>
      <template #footer>
        <el-button @click="detailVisible = false">關閉</el-button>
      </template>
    </el-dialog>

    <VariationOrderFormDialog v-model="formVisible" :order="formOrder" :site-categories="siteCategories"
      :photo-type-id="photoTypeId" @saved="load()" />
    <VariationOrderExportDialog v-model="exportVisible" :site-categories="siteCategories"
      :initial-site-category-id="filter.siteCategoryId"
      :initial-start-at="dates?.[0] ?? ''" :initial-end-at="dates?.[1] ?? ''" />
  </div>
</template>

<style scoped>
.variation-order-view { display: grid; gap: 16px; min-width: 0; }
.page-header, .result-heading, .filter-actions { display: flex; align-items: center; gap: 16px; flex-wrap: wrap; }
.page-header, .result-heading { justify-content: space-between; }
.page-actions { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; }
.page-title { margin: 0; font-size: 24px; font-weight: 600; }
.filters { display: grid; grid-template-columns: repeat(3, minmax(140px, 1fr)); gap: 16px; align-items: end; }
.filters .el-form-item { margin-bottom: 0; min-width: 0; }
.filters :deep(.el-date-editor) { width: 100%; min-width: 0; }
.filter-actions :deep(.el-button + .el-button) { margin-left: 8px; }
.results { background: var(--el-bg-color); border-top: 1px solid var(--el-border-color); min-width: 0; }
.result-heading { padding: 12px 16px; }
.el-pagination { padding: 16px 0; justify-content: flex-end; flex-wrap: wrap; }
.detail-body { min-height: 120px; }
.photo-pair { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 16px; margin-bottom: 16px; }
.photo-block { display: flex; flex-direction: column; align-items: center; gap: 8px; min-width: 0; }
.photo-block :deep(.photo-thumb.large) { max-width: 100%; }
.photo-label { font-size: 13px; font-weight: 500; color: var(--el-text-color-secondary); }
@media (max-width: 700px) {
  .filters { grid-template-columns: minmax(0, 1fr); }
  .photo-pair { grid-template-columns: minmax(0, 1fr); }
}
</style>
