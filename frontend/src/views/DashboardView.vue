<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useRouter } from 'vue-router'
import AppChart from '@/components/AppChart.vue'
import AppIcon from '@/components/AppIcon.vue'
import { getSpendingStats } from '@/api/accounting'
import type { SpendingStatsDto } from '@/api/accounting'
import type { EChartsOption } from 'echarts'
import { useAuthStore } from '@/stores/auth'
import { beijingParts, formatBeijingDate } from '@/utils/time'
import {
  addMonths,
  buildCalendarCells,
  formatChange,
  formatHkd,
  mergeTopCategories,
  monthLabel,
  mergeTopSites,
  weekdays,
} from '@/utils/dashboard'

const router = useRouter()
const auth = useAuthStore()
const isAdmin = computed(() => auth.roles.includes('Admin'))

const modules = [
  {
    path: '/attendance',
    title: '考勤薪酬',
    desc: '外部打卡數據拉取、工數統計、MPF/OT 薪酬計算、月結報表',
    icon: 'calendar-clock',
  },
  {
    path: '/accounting',
    title: '會計收據',
    desc: '收據拍照上傳、OCR 識別、支出按地盤分類、年度提取',
    icon: 'receipt',
  },
  {
    path: '/storage',
    title: '地盤文件',
    desc: '雲盤文件管理、地盤照片按時間/事件分類、賬戶權限',
    icon: 'hard-drive',
  },
]

function go(path: string) {
  router.push(path)
}

/** 當月 `YYYY-MM`。香港與北京同為 UTC+8，跟後端 `ExchangeRateRules.HkToday` 對齊。 */
function currentMonth(): string {
  const p = beijingParts(Date.now())
  return `${p.year}-${String(p.month).padStart(2, '0')}`
}

const month = ref(currentMonth())
/** 後端拒絕未來月份（400），按鈕直接鎖住，不讓用戶點了才看到錯誤。 */
const canGoNext = computed(() => month.value < currentMonth())
/** 後端最早 2000-01（SpendingMonth.Earliest），到底同樣鎖住，別等 400 再提示兩次。 */
const EARLIEST_MONTH = '2000-01'
const canGoPrev = computed(() => month.value > EARLIEST_MONTH)
const stats = ref<SpendingStatsDto | null>(null)
const loading = ref(false)
const error = ref('')

/** 取不到上月數據時顯示 —，環比也顯示 —。 */
const previous = computed(() => stats.value?.previousMonthTotalHkd ?? null)
const change = computed(() => (stats.value ? formatChange(stats.value.totalHkd, previous.value) : '—'))
const changeTone = computed(() => {
  const value = Number.parseFloat(change.value)
  if (Number.isNaN(value) || value === 0) return 'flat'
  return value > 0 ? 'up' : 'down'
})
const otherCategories = computed(() => (stats.value ? stats.value.categories.length - 7 : 0))

let requestId = 0
async function load() {
  const id = ++requestId
  loading.value = true
  try {
    const data = await getSpendingStats(month.value)
    if (id !== requestId) return
    stats.value = data
    error.value = ''
  } catch {
    if (id === requestId) error.value = '數據載入失敗，請稍後重試'
  } finally {
    if (id === requestId) loading.value = false
  }
}

watch(month, load, { immediate: true })

function shiftMonth(delta: number) {
  month.value = addMonths(month.value, delta)
}

function backToThisMonth() {
  month.value = currentMonth()
}

const rank = computed(() => (stats.value ? mergeTopCategories(stats.value.categories) : []))
const sites = computed(() => (stats.value ? mergeTopSites(stats.value.sites) : []))
const cells = computed(() => (stats.value ? buildCalendarCells(stats.value.month, stats.value.daily) : []))
const today = formatBeijingDate(Date.now())

/** 日曆色深：按當月單日最高支出歸一化到 0–1，0 是沒有支出。 */
function heatOf(amount: number): number {
  const peak = Math.max(0, ...(stats.value?.daily.map((item) => item.totalHkd) ?? []))
  return peak > 0 ? Math.min(amount / peak, 1) : 0
}

const trendOption = computed<EChartsOption>(() => {
  const trend = stats.value?.monthlyTrend ?? []
  return {
    color: ['#1D5BBF'],
    grid: { left: 16, right: 32, top: 24, bottom: 4, containLabel: true },
    tooltip: {
      trigger: 'axis',
      valueFormatter: (value: unknown) => `HKD ${formatHkd(Number(value))}`,
    },
    xAxis: {
      type: 'category',
      boundaryGap: false,
      data: trend.map((item) => item.month),
      axisLine: { lineStyle: { color: '#E5E7EB' } },
      axisTick: { show: false },
      axisLabel: { color: '#6B7280', hideOverlap: true, margin: 10 },
    },
    yAxis: {
      type: 'value',
      splitLine: { lineStyle: { color: '#F0F2F5' } },
      axisLabel: { color: '#6B7280', formatter: (value: number) => value.toLocaleString('en-US') },
    },
    series: [{
      type: 'line',
      name: '月支出',
      data: trend.map((item) => item.totalHkd),
      smooth: true,
      symbol: 'circle',
      symbolSize: 6,
      lineStyle: { width: 2 },
      itemStyle: { borderWidth: 2, borderColor: '#fff' },
      areaStyle: { opacity: 0.2 },
    }],
  }
})

const CATEGORY_COLORS = ['#1D5BBF', '#2E73E8', '#5B9BF0', '#8FBDF6', '#B7D2FA', '#D3E3FC', '#E8F0FC', '#9CA3AF']

const categoryOption = computed<EChartsOption>(() => {
  const items = rank.value
  const total = items.reduce((sum, item) => sum + item.totalHkd, 0)
  return {
    color: CATEGORY_COLORS.slice(0, Math.max(items.length, 1)),
    tooltip: {
      trigger: 'item',
      formatter: (params) => {
        const item = params as { name?: string; value?: number; percent?: number }
        return `${item.name ?? ''}<br/>HKD ${formatHkd(Number(item.value))}（${Number(item.percent ?? 0).toFixed(1)}%）`
      },
    },
    series: [{
      type: 'pie',
      radius: ['58%', '80%'],
      avoidLabelOverlap: false,
      label: { show: false },
      labelLine: { show: false },
      itemStyle: { borderColor: '#fff', borderWidth: 2 },
      data: items.map((item) => ({ name: item.name, value: item.totalHkd })),
      silent: false,
    }],
    graphic: [{
      type: 'text',
      left: 'center',
      top: '44%',
      style: { text: 'HKD', fill: '#6B7280', fontSize: 12, align: 'center' },
    }, {
      type: 'text',
      left: 'center',
      top: '52%',
      style: { text: formatHkd(total), fill: '#1F2937', fontSize: 16, fontWeight: 600, align: 'center' },
    }],
  }
})

const siteOption = computed<EChartsOption>(() => ({
  color: ['#1D5BBF'],
  grid: { left: 8, right: 96, top: 8, bottom: 8, containLabel: true },
  tooltip: {
    trigger: 'axis',
    axisPointer: { type: 'shadow' },
    valueFormatter: (value: unknown) => `HKD ${formatHkd(Number(value))}`,
  },
  xAxis: {
    type: 'value',
    splitLine: { lineStyle: { color: '#F0F2F5' } },
    axisLabel: { color: '#6B7280', formatter: (value: number) => value.toLocaleString('en-US') },
  },
  yAxis: {
    type: 'category',
    inverse: true,
    data: sites.value.map((item) => item.name),
    axisLine: { lineStyle: { color: '#E5E7EB' } },
    axisTick: { show: false },
    axisLabel: { color: '#1F2937', width: 140, overflow: 'truncate' },
  },
  series: [{
    type: 'bar',
    name: '地盤支出',
    data: sites.value.map((item) => item.totalHkd),
    barMaxWidth: 18,
    itemStyle: { borderRadius: [0, 4, 4, 0] },
    label: {
      show: true,
      position: 'right',
      distance: 6,
      color: '#6B7280',
      formatter: (params) => `HKD ${formatHkd(Number(params.value ?? 0))}`,
    },
  }],
}))
</script>

<template>
  <div class="dashboard">
    <!-- 非管理員：維持原來的模組入口 -->
    <template v-if="!isAdmin">
      <section class="hero mc-card">
        <div class="hero-text">
          <h1 class="hero-title">{{ auth.displayName ? `你好，${auth.displayName}` : '你好' }}</h1>
          <p class="hero-sub">一體化平台，四大模組待業務需求接入。</p>
        </div>
        <div class="hero-deco" />
      </section>

      <section class="modules">
        <article
          v-for="m in modules"
          :key="m.path"
          class="module-card mc-card mc-card--hover"
          tabindex="0"
          role="link"
          :aria-label="m.title"
          @click="go(m.path)"
          @keyup.enter="go(m.path)"
        >
          <div class="module-icon" :class="`module-icon--${m.icon}`">
            <AppIcon :name="m.icon" :size="24" />
          </div>
          <h2 class="module-title">{{ m.title }}</h2>
          <p class="module-desc">{{ m.desc }}</p>
          <div class="module-status">
            <span class="status-tag status-tag--pending">待接入</span>
          </div>
        </article>
      </section>
    </template>

    <!-- 管理員：支出儀表盤 -->
    <template v-else>
      <header class="toolbar">
        <div>
          <h1 class="page-title">支出儀表盤</h1>
          <p class="page-sub">全部金額已按當日匯率換算成港元，未填幣種的票據不計入。</p>
        </div>
        <div class="month-bar">
          <button type="button" class="month-btn" aria-label="上一個月" :disabled="!canGoPrev" @click="shiftMonth(-1)">
            <AppIcon name="chevrons-left" :size="16" />
          </button>
          <span class="month-label">{{ monthLabel(month) }}</span>
          <button
            type="button"
            class="month-btn"
            aria-label="下一個月"
            :disabled="!canGoNext"
            @click="shiftMonth(1)"
          >
            <AppIcon name="chevrons-right" :size="16" />
          </button>
          <button v-if="month !== currentMonth()" type="button" class="month-today" @click="backToThisMonth">
            本月
          </button>
        </div>
      </header>

      <el-alert v-if="error" :title="error" type="error" show-icon :closable="false">
        <button type="button" class="alert-retry" @click="load()">重試</button>
      </el-alert>

      <div v-loading="loading" class="dashboard-body">
        <!-- KPI -->
        <section class="kpi-grid">
          <article class="kpi mc-card">
            <span class="kpi-label">本月支出</span>
            <strong class="kpi-value tabular">HKD {{ formatHkd(stats?.totalHkd ?? 0) }}</strong>
            <span class="kpi-hint">
              <span class="change" :class="`change--${changeTone}`">
                <AppIcon v-if="changeTone === 'up'" name="arrow-up" :size="12" />
                <AppIcon v-else-if="changeTone === 'down'" name="arrow-down" :size="12" />
                {{ change }}
              </span>
              較上月
            </span>
          </article>
          <article class="kpi mc-card">
            <span class="kpi-label">票據張數</span>
            <strong class="kpi-value tabular">{{ stats?.receiptCount ?? 0 }} <small>張</small></strong>
            <span class="kpi-hint">
              {{ stats && stats.receiptCount > 0 ? `每張平均 HKD ${formatHkd(stats.totalHkd / stats.receiptCount)}` : '本月沒有票據' }}
            </span>
          </article>
          <article class="kpi mc-card">
            <span class="kpi-label">上月支出</span>
            <strong class="kpi-value tabular">{{ previous == null ? '—' : `HKD ${formatHkd(previous)}` }}</strong>
            <span class="kpi-hint">{{ previous == null ? '上月沒有票據可比' : '上月同口徑合計' }}</span>
          </article>
          <article
            class="kpi mc-card"
            :class="{ 'kpi--alert': (stats?.pendingRateCount ?? 0) > 0, 'kpi--link': (stats?.pendingRateCount ?? 0) > 0 }"
            :role="(stats?.pendingRateCount ?? 0) > 0 ? 'link' : undefined"
            :tabindex="(stats?.pendingRateCount ?? 0) > 0 ? 0 : undefined"
            @click="(stats?.pendingRateCount ?? 0) > 0 && router.push('/system/basis/exchange-rates')"
            @keyup.enter="(stats?.pendingRateCount ?? 0) > 0 && router.push('/system/basis/exchange-rates')"
          >
            <span class="kpi-label">待補匯率</span>
            <strong class="kpi-value tabular">{{ stats?.pendingRateCount ?? 0 }} <small>張</small></strong>
            <span class="kpi-hint">
              {{ (stats?.pendingRateCount ?? 0) > 0 ? '點擊前往匯率管理補齊' : '全部票據已折算' }}
            </span>
          </article>
        </section>

        <!-- 支出趨勢 -->
        <section class="panel panel--trend mc-card">
          <div class="panel-head">
            <h2 class="panel-title">支出趨勢</h2>
            <span class="panel-hint">近 12 個月</span>
          </div>
          <AppChart v-if="stats && stats.monthlyTrend.some((item) => item.totalHkd > 0)" :option="trendOption" height="240px" />
          <el-empty v-else description="本月尚無支出記錄" :image-size="64" />
        </section>

        <!-- 分類排行 -->
        <section class="panel panel--categories mc-card">
          <div class="panel-head">
            <h2 class="panel-title">分類支出排行</h2>
            <span v-if="rank.length" class="panel-hint">
              {{ otherCategories > 0 ? `前 7 類 + 其他（${otherCategories} 類）` : `共 ${rank.length} 類` }}
            </span>
          </div>
          <div v-if="stats && stats.categories.length" class="category-layout">
            <AppChart class="category-chart" :option="categoryOption" height="240px" />
            <ol class="rank-list">
              <li v-for="(item, index) in rank" :key="item.dictId" class="rank-item">
                <span class="rank-index tabular">{{ index + 1 }}</span>
                <span class="rank-name" :title="item.name">{{ item.name }}</span>
                <span class="rank-count">{{ item.count }} 筆</span>
                <span class="rank-amount tabular">-{{ formatHkd(item.totalHkd) }}</span>
              </li>
            </ol>
          </div>
          <el-empty v-else description="本月尚無支出記錄" :image-size="64" />
        </section>

        <!-- 支出日曆 -->
        <section class="panel panel--calendar mc-card">
          <div class="panel-head">
            <h2 class="panel-title">支出日曆</h2>
            <span class="panel-hint">每天合計，深色表示金額高</span>
          </div>
          <div class="calendar-wrap">
            <div class="calendar">
              <span v-for="label in weekdays" :key="label" class="calendar-head">{{ label }}</span>
              <div
                v-for="(cell, index) in cells"
                :key="cell.date ?? `blank-${index}`"
                class="calendar-cell"
                :class="{
                  'is-blank': !cell.date,
                  'is-filled': cell.date && cell.amount > 0,
                  'is-deep': cell.date && cell.amount > 0 && heatOf(cell.amount) >= 0.55,
                  'is-today': cell.date === today,
                }"
                :style="cell.date ? { '--heat': heatOf(cell.amount) } : undefined"
                :title="cell.date ? (cell.amount > 0 ? `${cell.date}：HKD ${formatHkd(cell.amount)}（${cell.count} 筆）` : `${cell.date}：沒有支出`) : undefined"
              >
                <template v-if="cell.date">
                  <span class="cell-day tabular">{{ cell.day }}</span>
                  <span v-if="cell.amount > 0" class="cell-amount tabular">-{{ formatHkd(cell.amount) }}</span>
                </template>
              </div>
            </div>
          </div>
        </section>

        <!-- 地盤排行 -->
        <section class="panel panel--sites mc-card">
          <div class="panel-head">
            <h2 class="panel-title">地盤支出</h2>
            <span class="panel-hint">前 10 個地盤</span>
          </div>
          <div class="panel-fill">
            <AppChart v-if="sites.length" :option="siteOption" height="100%" />
            <el-empty v-else description="本月還沒有地盤分類的支出" :image-size="64" />
          </div>
        </section>
      </div>
    </template>
  </div>
</template>

<style scoped>
.dashboard {
  display: flex;
  flex-direction: column;
  gap: 24px;
}

.hero {
  position: relative;
  display: flex;
  align-items: center;
  min-height: 148px;
  padding: 32px 36px;
  overflow: hidden;
  color: #fff;
  background: linear-gradient(120deg, #1D5BBF 0%, #2E73E8 55%, #5C8AD9 100%);
  border: none;
}

.hero-title {
  margin: 0 0 6px;
  font-size: 24px;
  font-weight: 600;
}

.hero-sub {
  margin: 0;
  color: rgb(255 255 255 / 85%);
}

.hero-deco {
  position: absolute;
  inset: 0;
  pointer-events: none;
  background-image:
    linear-gradient(rgb(255 255 255 / 8%) 1px, transparent 1px),
    linear-gradient(90deg, rgb(255 255 255 / 8%) 1px, transparent 1px);
  background-size: 32px 32px;
  mask-image: radial-gradient(ellipse at 90% 20%, #000 0%, transparent 70%);
}

.modules {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(300px, 1fr));
  gap: 24px;
}

.module-card {
  padding: 24px;
  cursor: pointer;
}

.module-icon {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  width: 48px;
  height: 48px;
  margin-bottom: 16px;
  border-radius: 10px;
  color: #fff;
}

.module-icon--calendar-clock {
  background: linear-gradient(135deg, #1D5BBF, #2E73E8);
}

.module-icon--receipt {
  background: linear-gradient(135deg, #18A058, #3DBE7A);
}

.module-icon--hard-drive {
  background: linear-gradient(135deg, #6B7280, #9CA3AF);
}

.module-title {
  margin: 0 0 8px;
  font-size: 18px;
  font-weight: 500;
}

.module-desc {
  margin: 0 0 16px;
  min-height: 40px;
  color: var(--mc-text-secondary);
  line-height: 20px;
}

.status-tag {
  display: inline-flex;
  align-items: center;
  padding: 2px 10px;
  border-radius: 999px;
  font-size: 12px;
}

.status-tag--pending {
  background: rgb(230 162 60 / 12%);
  color: #b2741f;
}

.toolbar {
  display: flex;
  flex-wrap: wrap;
  align-items: flex-end;
  justify-content: space-between;
  gap: 16px;
}

.page-title {
  margin: 0 0 4px;
  font-size: 24px;
  font-weight: 600;
}

.page-sub {
  margin: 0;
  font-size: 12px;
  color: var(--mc-text-secondary);
}

.month-bar {
  display: flex;
  align-items: center;
  gap: 8px;
  padding: 4px 6px;
  background: var(--mc-card);
  border: 1px solid var(--mc-border);
  border-radius: var(--mc-radius);
}

.month-btn,
.month-today {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  height: 28px;
  border: none;
  border-radius: 6px;
  background: transparent;
  color: var(--mc-text-secondary);
  cursor: pointer;
  transition: background 200ms, color 200ms;
}

.month-btn {
  width: 28px;
}

.month-today {
  padding: 0 10px;
  font-size: 12px;
  color: var(--mc-primary);
}

.month-btn:hover,
.month-today:hover {
  background: var(--mc-primary-bg);
  color: var(--mc-primary);
}

.month-btn:disabled,
.month-btn:disabled:hover {
  color: #C4C9D2;
  cursor: not-allowed;
  background: transparent;
}

.month-btn:focus-visible,
.month-today:focus-visible,
.module-card:focus-visible {
  outline: 2px solid var(--mc-primary);
  outline-offset: 2px;
}

.month-label {
  min-width: 92px;
  text-align: center;
  font-weight: 500;
}

.dashboard-body {
  display: grid;
  grid-template-columns: repeat(12, minmax(0, 1fr));
  gap: 20px;
}

.dashboard-body > * {
  min-width: 0;
}

.kpi-grid {
  grid-column: 1 / -1;
  display: grid;
  grid-template-columns: repeat(4, minmax(0, 1fr));
  gap: 20px;
}

.panel--trend {
  grid-column: span 8;
}

.panel--categories {
  grid-column: span 4;
}

.panel--calendar {
  grid-column: span 5;
}

.panel--sites {
  grid-column: span 7;
}

@media (max-width: 1439px) {
  .panel--trend,
  .panel--categories {
    grid-column: span 6;
  }

  .panel--calendar,
  .panel--sites {
    grid-column: 1 / -1;
  }

  .category-layout {
    grid-template-columns: minmax(120px, 150px) minmax(0, 1fr);
    gap: 16px;
  }
}

@media (max-width: 1279px) {
  .kpi-grid {
    grid-template-columns: repeat(2, minmax(0, 1fr));
  }

  .panel--trend,
  .panel--categories,
  .panel--calendar,
  .panel--sites {
    grid-column: 1 / -1;
  }
}

@media (max-width: 720px) {
  .kpi-grid {
    grid-template-columns: 1fr;
  }
}

.kpi {
  display: flex;
  flex-direction: column;
  gap: 6px;
  padding: 20px 24px;
}

.kpi--alert {
  border-color: rgb(230 162 60 / 55%);
}

.kpi--link {
  cursor: pointer;
}

.kpi--link:hover,
.kpi--link:focus-visible {
  border-color: rgb(230 162 60 / 85%);
  outline: none;
  box-shadow: 0 6px 18px rgb(29 91 191 / 12%);
}

.alert-retry {
  margin-top: 6px;
  padding: 4px 14px;
  font: inherit;
  font-size: 12px;
  color: #B42318;
  cursor: pointer;
  background: #fff;
  border: 1px solid #B42318;
  border-radius: 999px;
}

.alert-retry:hover {
  color: #fff;
  background: #B42318;
}

.kpi-label {
  font-size: 12px;
  color: var(--mc-text-secondary);
}

.kpi-value {
  font-size: 24px;
  font-weight: 600;
  line-height: 1.3;
}

.kpi-value small {
  font-size: 12px;
  font-weight: 400;
  color: var(--mc-text-secondary);
}

.kpi-hint {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  font-size: 12px;
  color: var(--mc-text-secondary);
}

.change {
  display: inline-flex;
  align-items: center;
  gap: 2px;
  font-weight: 500;
}

.change--up {
  color: var(--mc-danger);
}

.change--down {
  color: var(--mc-success);
}

.change--flat {
  color: var(--mc-text-secondary);
}

.panel {
  display: flex;
  flex-direction: column;
  min-width: 0;
  padding: 20px 24px;
}

.panel :deep(.el-empty) {
  margin: auto 0;
  padding: 16px 0;
}

.panel-fill {
  display: flex;
  flex: 1;
  justify-content: center;
  min-height: 160px;
}

.panel-head {
  display: flex;
  align-items: baseline;
  justify-content: space-between;
  gap: 16px;
  margin-bottom: 12px;
}

.panel-title {
  margin: 0;
  font-size: 18px;
  font-weight: 500;
}

.panel-hint {
  font-size: 12px;
  color: var(--mc-text-secondary);
}

.category-layout {
  display: grid;
  grid-template-columns: minmax(150px, 176px) minmax(0, 1fr);
  gap: 20px;
  align-items: center;
}

.category-chart {
  min-width: 0;
}

.rank-list {
  display: flex;
  flex-direction: column;
  gap: 4px;
  margin: 0;
  padding: 0;
  list-style: none;
}

.rank-item {
  display: grid;
  grid-template-columns: 20px minmax(0, 1fr) auto auto;
  gap: 8px;
  align-items: center;
  padding: 7px 8px;
  border-radius: 6px;
}

.rank-item:hover {
  background: var(--mc-primary-bg);
}

.rank-index {
  font-weight: 600;
  color: var(--mc-primary);
  text-align: center;
}

.rank-name {
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.rank-count {
  font-size: 12px;
  color: var(--mc-text-secondary);
  white-space: nowrap;
}

.rank-amount {
  min-width: 84px;
  font-weight: 500;
  text-align: right;
}

.calendar-wrap {
  display: flex;
  justify-content: center;
}

.calendar {
  display: grid;
  flex: 1;
  grid-template-columns: repeat(7, minmax(0, 1fr));
  gap: 8px;
  max-width: 780px;
}

.calendar-head {
  padding-bottom: 4px;
  font-size: 12px;
  color: var(--mc-text-secondary);
  text-align: center;
}

.calendar-cell {
  display: flex;
  flex-direction: column;
  justify-content: space-between;
  min-height: 56px;
  padding: 6px 8px;
  border-radius: 8px;
  background: #F5F7FA;
}

.calendar-cell.is-blank {
  background: transparent;
}

.calendar-cell.is-filled {
  background: rgb(29 91 191 / calc(0.08 + var(--heat, 0) * 0.42));
}

.calendar-cell.is-today {
  outline: 2px solid #1D5BBF;
  outline-offset: -2px;
}

.cell-day {
  font-weight: 500;
}

.cell-amount {
  overflow: hidden;
  font-size: 11px;
  color: #1D5BBF;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.calendar-cell.is-deep .cell-day,
.calendar-cell.is-deep .cell-amount {
  color: #fff;
}

.tabular {
  font-variant-numeric: tabular-nums;
}

</style>
