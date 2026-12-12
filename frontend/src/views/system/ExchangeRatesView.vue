<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { ElMessage, ElMessageBox } from 'element-plus'
import AppIcon from '@/components/AppIcon.vue'
import {
  backfillReceiptHkd,
  listExchangeRates,
  syncExchangeRates,
  type ExchangeRateRow,
} from '@/api/system'
import { addBeijingDays, formatBeijingDate, formatBeijingDateTime } from '@/utils/time'

/**
 * 匯率管理：只讀列表 + 兩個手動動作（同步區間、回填歷史票據）。
 * 匯率由 Frankfurter（歐洲央行）提供；票據保存時後端會自己查表/補表，這裡不參與。
 * 進頁面只讀，不做任何隱式寫入。
 */
// 日期一律按香港時間算，不要用瀏覽器本地時區（人在外地或時區不同會差一天）
function defaultRange(): [string, string] {
  const end = formatBeijingDate(new Date())
  return [addBeijingDays(end, -29), end]
}

const currencyLabels: Record<string, string> = { CNY: 'CNY 人民幣', USD: 'USD 美元' }

const range = ref<[string, string]>(defaultRange())
const currency = ref('')
const rows = ref<ExchangeRateRow[]>([])
const loadFailed = ref(false)
const pendingReceipts = ref(0)
const lastFetchedAt = ref<string | null>(null)
const loading = ref(false)
const syncing = ref(false)
const backfilling = ref(false)

const currencyOptions = [
  { label: '全部幣種', value: '' },
  { label: 'CNY 人民幣', value: 'CNY' },
  { label: 'USD 美元', value: 'USD' },
]

const pendingText = computed(() => `待補匯率票據 ${pendingReceipts.value} 張`)
const fetchedText = computed(() =>
  lastFetchedAt.value ? `最後同步 ${formatBeijingDateTime(lastFetchedAt.value)}` : '尚未同步過',
)
const emptyText = computed(() =>
  loadFailed.value ? '載入失敗，請稍後重試' : '這個區間還沒有匯率，按「同步區間」補上',
)

async function load() {
  loading.value = true
  try {
    const data = await listExchangeRates({
      from: range.value[0],
      to: range.value[1],
      currency: currency.value || undefined,
    })
    rows.value = data.items
    pendingReceipts.value = data.pendingReceipts
    lastFetchedAt.value = data.lastFetchedAt
    loadFailed.value = false
  } catch {
    // 載入失敗不要把畫面清成「空」，否則會誤報成「這個區間沒有匯率」
    loadFailed.value = true
  } finally {
    loading.value = false
  }
}

async function sync() {
  // 先把要同步的區間固定下來：使用者中途改日期不影響這次請求
  const [from, to] = range.value
  syncing.value = true
  try {
    const result = await syncExchangeRates({ from, to })
    if (result.failedDays > 0) {
      ElMessage.warning(`已寫入 ${result.stored} 筆，但有 ${result.failedDays} 天抓取失敗`)
    } else {
      ElMessage.success(`已寫入 ${result.stored} 筆，略過 ${result.skipped} 筆既有資料`)
    }
    await load()
  } catch {
    // 失敗提示由全域攔截器顯示，這裡不重複彈
  } finally {
    syncing.value = false
  }
}

async function backfill() {
  try {
    await ElMessageBox.confirm('會補齊所有「有金額但沒港元金額」的票據，確定嗎？', '回填歷史票據', {
      type: 'warning',
      confirmButtonText: '回填',
      cancelButtonText: '取消',
    })
  } catch {
    return
  }
  backfilling.value = true
  try {
    const result = await backfillReceiptHkd({})
    ElMessage.success(`補齊 ${result.updated} 張，仍缺 ${result.stillPending} 張`)
    await load()
  } catch {
    // 同上
  } finally {
    backfilling.value = false
  }
}

onMounted(load)
</script>

<template>
  <div class="rates-view">
    <div class="page-header">
      <div>
        <h1 class="page-title">匯率管理</h1>
        <p class="page-desc">
          每天由 Frankfurter（歐洲央行）提供匯率；票據保存時自動折算港元，這裡只補歷史與缺漏。
          只讀，不會手動改匯率。
        </p>
      </div>
      <div class="page-summary">{{ pendingText }} · {{ fetchedText }}</div>
    </div>

    <section class="mc-card panel">
      <div class="toolbar">
        <el-date-picker
          v-model="range"
          type="daterange"
          value-format="YYYY-MM-DD"
          :clearable="false"
          range-separator="至"
          start-placeholder="開始日期"
          end-placeholder="結束日期"
          @change="load"
        />
        <el-select v-model="currency" style="width: 160px" @change="load">
          <el-option v-for="option in currencyOptions" :key="option.value" :label="option.label" :value="option.value" />
        </el-select>
        <el-button type="primary" :loading="syncing" @click="sync">
          <AppIcon name="refresh-cw" :size="14" style="margin-right: 4px" />同步區間
        </el-button>
        <el-button :loading="backfilling" @click="backfill">
          <AppIcon name="banknote" :size="14" style="margin-right: 4px" />回填歷史票據
        </el-button>
      </div>

      <el-table v-loading="loading" :data="rows" max-height="560" style="width: 100%">
        <el-table-column prop="date" label="日期" width="130" />
        <el-table-column label="幣種" width="130">
          <template #default="{ row }">{{ currencyLabels[row.currency] ?? row.currency }}</template>
        </el-table-column>
        <el-table-column label="匯率（1 外幣 = HKD）" min-width="180" align="right">
          <template #default="{ row }">
            <span class="numeric">{{ row.rateToHkd.toFixed(4) }}</span>
          </template>
        </el-table-column>
        <el-table-column prop="source" label="來源" width="120" />
        <el-table-column label="抓取時間" min-width="180">
          <template #default="{ row }">{{ formatBeijingDateTime(row.fetchedAt) }}</template>
        </el-table-column>
        <template #empty>
          <el-empty :description="emptyText" />
        </template>
      </el-table>
    </section>
  </div>
</template>

<style scoped>
.rates-view {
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

.numeric {
  font-variant-numeric: tabular-nums;
}
</style>
