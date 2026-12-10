<script setup lang="ts">
import { computed, onMounted, reactive, ref } from 'vue'
import { ElMessage, ElMessageBox, type FormInstance, type FormRules } from 'element-plus'
import AppIcon from '@/components/AppIcon.vue'
import {
  createHoliday,
  deleteHoliday,
  getHolidaySettings,
  listHolidays,
  saveHolidaySettings,
  syncHolidays,
  updateHoliday,
  type HolidayDto,
} from '@/api/system'

const thisYear = new Date().getFullYear()
const yearOptions = Array.from({ length: 5 }, (_, index) => thisYear - 1 + index)
const year = ref(thisYear)

const holidays = ref<HolidayDto[]>([])
const loading = ref(false)
const syncing = ref(false)
const syncWarnings = ref<string[]>([])
const togglingIds = ref<string[]>([])
const winterSolstice = ref<'christmas' | 'winter'>('christmas')
const winterDate = ref('')

const statutoryCount = computed(() => holidays.value.filter((row) => row.kind === 'statutory').length)
const enabledCount = computed(() => holidays.value.filter((row) => row.enabled).length)

const WEEKDAYS = ['日', '一', '二', '三', '四', '五', '六']
function weekdayOf(date: string) {
  const [year, month, day] = date.split('-').map(Number)
  return `星期${WEEKDAYS[new Date(year, month - 1, day).getDay()]}`
}

async function load() {
  loading.value = true
  try {
    const [rows, settings] = await Promise.all([listHolidays(year.value), getHolidaySettings(year.value)])
    holidays.value = rows
    winterSolstice.value = settings.useWinterSolstice ? 'winter' : 'christmas'
    winterDate.value = settings.winterSolsticeDate ?? ''
  } catch {
    holidays.value = []
  } finally {
    loading.value = false
  }
}

async function saveSettings() {
  // 還沒選日期就先不存，等選了日期再一起寫。
  if (winterSolstice.value === 'winter' && !winterDate.value) return
  try {
    await saveHolidaySettings({
      year: year.value,
      useWinterSolstice: winterSolstice.value === 'winter',
      winterSolsticeDate: winterSolstice.value === 'winter' ? winterDate.value : null,
    })
  } catch {
    /* 攔截器已提示 */
  }
}

async function changeYear() {
  syncWarnings.value = []
  await load()
}

async function sync() {
  if (winterSolstice.value === 'winter' && !winterDate.value) {
    ElMessage.warning('選了冬節，請先選冬節日期')
    return
  }
  try {
    await ElMessageBox.confirm(
      `同步會把 ${year.value} 年現有的假期記錄全部過期，再從 1823 重新寫入。`,
      '同步 1823 假期',
      { confirmButtonText: '同步', cancelButtonText: '取消', type: 'warning' },
    )
  } catch {
    return
  }
  syncing.value = true
  try {
    const result = await syncHolidays({
      year: year.value,
      useWinterSolstice: winterSolstice.value === 'winter',
      winterSolsticeDate: winterSolstice.value === 'winter' ? winterDate.value : null,
    })
    syncWarnings.value = result.warnings
    ElMessage.success(`已寫入 ${result.inserted} 天`)
    await load()
  } catch {
    /* 攔截器已提示 */
  } finally {
    syncing.value = false
  }
}

async function handleEnabled(row: HolidayDto, value: string | number | boolean) {
  const enabled = Boolean(value)
  if (togglingIds.value.includes(row.id)) return
  togglingIds.value = [...togglingIds.value, row.id]
  try {
    const updated = await updateHoliday(row.id, { date: row.date, name: row.name, enabled })
    row.enabled = updated.enabled
  } finally {
    togglingIds.value = togglingIds.value.filter((id) => id !== row.id)
  }
}

// ---------- 新增 / 編輯 ----------
const dialogVisible = ref(false)
const editingId = ref<string | null>(null)
const submitting = ref(false)
const formRef = ref<FormInstance>()
const form = reactive({ date: '', name: '', enabled: true })
const rules: FormRules<typeof form> = {
  date: [{ required: true, message: '請選日期', trigger: 'change' }],
  name: [{ required: true, message: '請輸入名稱', trigger: 'blur' }],
}

function openCreate() {
  editingId.value = null
  form.date = ''
  form.name = ''
  form.enabled = true
  dialogVisible.value = true
}

function openEdit(row: HolidayDto) {
  editingId.value = row.id
  form.date = row.date
  form.name = row.name
  form.enabled = row.enabled
  dialogVisible.value = true
}

async function submit() {
  const valid = await formRef.value?.validate().catch(() => false)
  if (!valid) return
  submitting.value = true
  try {
    const payload = { date: form.date, name: form.name.trim(), enabled: form.enabled }
    if (editingId.value) {
      await updateHoliday(editingId.value, payload)
      ElMessage.success('假期已更新')
    } else {
      await createHoliday(payload)
      ElMessage.success('假期已新增')
    }
    dialogVisible.value = false
    await load()
  } catch {
    /* 攔截器已提示 */
  } finally {
    submitting.value = false
  }
}

async function remove(row: HolidayDto) {
  try {
    await ElMessageBox.confirm(`確定刪除「${row.name}」嗎？`, '刪除假期', {
      confirmButtonText: '刪除',
      cancelButtonText: '取消',
      type: 'warning',
    })
    await deleteHoliday(row.id)
    ElMessage.success('假期已刪除')
    await load()
  } catch {
    /* 已取消或攔截器已提示 */
  }
}

onMounted(load)
</script>

<template>
  <div class="holiday-view">
    <div class="page-header">
      <div>
        <h1 class="page-title">假期日曆</h1>
        <p class="page-desc">
          法定假日就是勞工假；由 1823 帶入後可以逐天開關、改日期或名稱。只有開啟的假日才會在考勤卡同步時補打卡明細。
        </p>
      </div>
      <div class="page-summary">{{ statutoryCount }} 天法定 · {{ enabledCount }} 天啟用</div>
    </div>

    <section class="mc-card panel">
      <div class="toolbar">
        <el-select v-model="year" style="width: 120px" @change="changeYear">
          <el-option v-for="option in yearOptions" :key="option" :label="`${option} 年`" :value="option" />
        </el-select>
        <el-radio-group v-model="winterSolstice" @change="saveSettings">
          <el-radio-button value="christmas">聖誕節</el-radio-button>
          <el-radio-button value="winter">冬節</el-radio-button>
        </el-radio-group>
        <el-date-picker
          v-if="winterSolstice === 'winter'"
          v-model="winterDate"
          type="date"
          value-format="YYYY-MM-DD"
          placeholder="冬節日期"
          style="width: 150px"
          @change="saveSettings"
        />
        <el-button type="primary" :loading="syncing" @click="sync">
          <AppIcon name="refresh-cw" :size="14" style="margin-right: 4px" />同步 1823
        </el-button>
        <!-- <el-button @click="openCreate">
          <AppIcon name="plus" :size="14" style="margin-right: 4px" />新增假日
        </el-button> -->
      </div>

      <el-alert
        v-for="warning in syncWarnings"
        :key="warning"
        type="warning"
        :title="warning"
        :closable="false"
        show-icon
        class="sync-warning"
      />

      <el-table v-loading="loading" :data="holidays" row-key="id">
        <el-table-column label="日期" width="130">
          <template #default="{ row }"><span class="date">{{ row.date }}</span></template>
        </el-table-column>
        <el-table-column label="星期" width="80">
          <template #default="{ row }">{{ weekdayOf(row.date) }}</template>
        </el-table-column>
        <el-table-column label="名稱" min-width="180" show-overflow-tooltip>
          <template #default="{ row }">{{ row.name }}</template>
        </el-table-column>
        <el-table-column label="類型" width="90" align="center">
          <template #default="{ row }">
            <el-tag size="small" effect="plain" :type="row.kind === 'statutory' ? 'danger' : 'info'">
              {{ row.kind === 'statutory' ? '法定' : '公眾' }}
            </el-tag>
          </template>
        </el-table-column>
        <el-table-column label="啟用" width="80" align="center">
          <template #default="{ row }">
            <el-switch
              :model-value="row.enabled"
              :loading="togglingIds.includes(row.id)"
              @change="handleEnabled(row, $event)"
            />
          </template>
        </el-table-column>
        <el-table-column label="來源" width="80" align="center">
          <template #default="{ row }">
            <span class="cell-muted">{{ row.source === 'ical' ? '1823' : '手動' }}</span>
          </template>
        </el-table-column>
        <el-table-column label="操作" width="130" align="center">
          <template #default="{ row }">
            <el-button link type="primary" @click="openEdit(row)">編輯</el-button>
            <el-button link type="danger" @click="remove(row)">刪除</el-button>
          </template>
        </el-table-column>
        <template #empty>
          <el-empty description="這一年還沒有假期記錄，按「同步 1823」帶入" />
        </template>
      </el-table>
    </section>

    <el-dialog
      v-model="dialogVisible"
      :title="editingId ? '編輯假日' : '新增假日'"
      width="440px"
      :close-on-click-modal="false"
      @closed="formRef?.clearValidate()"
    >
      <el-form ref="formRef" :model="form" :rules="rules" label-position="top">
        <el-form-item label="日期" prop="date">
          <el-date-picker
            v-model="form.date"
            type="date"
            value-format="YYYY-MM-DD"
            placeholder="選日期"
            style="width: 100%"
          />
        </el-form-item>
        <el-form-item label="名稱" prop="name">
          <el-input v-model="form.name" maxlength="50" placeholder="例如：佛誕" />
        </el-form-item>
        <el-form-item label="啟用">
          <el-switch v-model="form.enabled" />
          <span class="form-hint">關閉後不會在考勤卡同步時補這一天的打卡明細。</span>
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="dialogVisible = false">取消</el-button>
        <el-button type="primary" :loading="submitting" @click="submit">
          {{ editingId ? '保存' : '新增' }}
        </el-button>
      </template>
    </el-dialog>
  </div>
</template>

<style scoped>
.holiday-view {
  display: flex;
  flex-direction: column;
  gap: 16px;
}

.page-header {
  display: flex;
  align-items: flex-start;
  justify-content: space-between;
  gap: 16px;
}

.page-title {
  margin: 0 0 4px;
  font-size: 24px;
  font-weight: 600;
}

.page-desc {
  margin: 0;
  max-width: 760px;
  color: var(--mc-text-secondary);
}

.page-summary {
  flex: none;
  padding-top: 4px;
  color: var(--mc-text-secondary);
  font-variant-numeric: tabular-nums;
}

.panel {
  padding: 16px;
}

.toolbar {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 12px;
  margin-bottom: 12px;
}

.sync-warning {
  margin-bottom: 8px;
}

.date {
  font-variant-numeric: tabular-nums;
}

.cell-muted {
  color: var(--mc-text-secondary);
  font-size: 12px;
}

.form-hint {
  margin-left: 10px;
  color: var(--mc-text-secondary);
  font-size: 12px;
}
</style>
