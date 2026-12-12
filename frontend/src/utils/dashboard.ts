/**
 * 工作台支出儀表盤的純計算：月份、日曆補格、分類 Top-N、環比文案、金額格式化。
 * 不碰 DOM、不發請求；月份字串一律 `YYYY-MM`，日期一律 `YYYY-MM-DD`（與後端一致，不跟瀏覽器時區走）。
 */

export interface DailySpend {
  date: string
  totalHkd: number
  count: number
}

export interface MonthlySpend {
  month: string
  totalHkd: number
}

export interface CategorySpend {
  dictId: string
  name: string
  totalHkd: number
  count: number
  share: number
}

export interface SiteSpend {
  dictId: string | null
  name: string
  totalHkd: number
  count: number
}

/** 日曆一格；`date` 為 null 是月初前的空白格。 */
export interface CalendarCell {
  date: string | null
  day: number
  amount: number
  count: number
}

const pad = (n: number) => String(n).padStart(2, '0')

function parseMonth(month: string): { year: number; month: number } {
  const match = /^(\d{4})-(\d{2})$/.exec(month)
  if (!match) throw new Error(`月份格式必須是 YYYY-MM：${month}`)
  const year = Number(match[1])
  const monthNumber = Number(match[2])
  // 與後端 SpendingMonth.Earliest（2000-01）和月份範圍對齊，壞資料當場拋，不悄悄跨年
  if (monthNumber < 1 || monthNumber > 12) throw new Error(`月份必須是 01-12：${month}`)
  if (year < 2000 || year > 9999) throw new Error(`年份必須在 2000-9999：${month}`)
  return { year, month: monthNumber }
}

/** 月末的第幾天：用 UTC 的 0 號（即上月末）取天數，閏年自然正確。 */
function daysInMonth(year: number, month: number): number {
  return new Date(Date.UTC(year, month, 0)).getUTCDate()
}

export function monthRange(month: string): { start: string; end: string } {
  const { year, month: m } = parseMonth(month)
  return { start: `${month}-01`, end: `${month}-${pad(daysInMonth(year, m))}` }
}

/** 加減月份，跨年自動折返。 */
export function addMonths(month: string, delta: number): string {
  const { year, month: m } = parseMonth(month)
  const total = year * 12 + (m - 1) + delta
  return `${Math.floor(total / 12)}-${pad((total % 12) + 1)}`
}

export function monthLabel(month: string): string {
  const { year, month: m } = parseMonth(month)
  return `${year}年${m}月`
}

/** 整個月每一天一格，月初前的空白格補到週日起算那一欄。 */
export function buildCalendarCells(month: string, daily: DailySpend[]): CalendarCell[] {
  const { year, month: m } = parseMonth(month)
  const byDate = new Map(daily.map((item) => [item.date, item]))
  const lead = new Date(Date.UTC(year, m - 1, 1)).getUTCDay()
  const cells: CalendarCell[] = Array.from({ length: lead }, () => ({ date: null, day: 0, amount: 0, count: 0 }))
  for (let day = 1; day <= daysInMonth(year, m); day++) {
    const date = `${month}-${pad(day)}`
    const hit = byDate.get(date)
    cells.push({ date, day, amount: hit?.totalHkd ?? 0, count: hit?.count ?? 0 })
  }
  return cells
}

/** 分類超過上限時，前 `max` 類保留、其餘合併成「其他」放最後；合計為 0 的類不佔位。 */
export function mergeTopCategories(categories: CategorySpend[], max = 7): CategorySpend[] {
  const ranked = categories.filter((item) => item.totalHkd > 0).sort((a, b) => b.totalHkd - a.totalHkd)
  if (ranked.length <= max) return ranked
  const head = ranked.slice(0, max)
  const rest = ranked.slice(max)
  const totalHkd = rest.reduce((sum, item) => sum + item.totalHkd, 0)
  if (totalHkd <= 0) return head
  return [...head, {
    dictId: 'other',
    name: '其他',
    totalHkd,
    count: rest.reduce((sum, item) => sum + item.count, 0),
    share: rest.reduce((sum, item) => sum + item.share, 0),
  }]
}

/** 環比文案；沒有上月數據（null）或上月為 0 時回 `—`，不製造 Infinity / NaN。 */
export function formatChange(current: number, previous: number | null): string {
  if (previous == null || previous === 0) return '—'
  const change = ((current - previous) / previous) * 100
  if (change === 0) return '0.0%'
  return `${change > 0 ? '+' : ''}${change.toFixed(1)}%`
}

const isUnspecified = (item: SiteSpend) => item.dictId === null || item.dictId === undefined

/** 地盤排行：金額降序、「未指定」固定最後、零支出的不列。 */
export function topSites(sites: SiteSpend[], max = 10): SiteSpend[] {
  const ordered = sites
    .filter((item) => item.totalHkd > 0)
    .sort((a, b) => b.totalHkd - a.totalHkd)
  const named = ordered.filter((item) => !isUnspecified(item))
  const unspecified = ordered.filter((item) => isUnspecified(item))
  return [...named.slice(0, max - unspecified.length), ...unspecified].slice(0, max)
}

/**
 * 地盤圖表用量：最多 10 條，超出部分合併成「其他（N 個地盤）」放最後；
 * 有「未指定」時永遠壓在最後，保留下方圖表一眼看到哪個地盤最花錢。
 */
export function mergeTopSites(sites: SiteSpend[], max = 10): SiteSpend[] {
  const ranked = sites.filter((item) => item.totalHkd > 0)
  if (ranked.length <= max) return topSites(ranked, max)
  const unspecified = ranked.find(isUnspecified)
  const named = ranked.filter((item) => !isUnspecified(item)).sort((a, b) => b.totalHkd - a.totalHkd)
  const head = named.slice(0, max - 1)
  const rest = named.slice(max - 1)
  if (rest.length) {
    head.push({
      dictId: 'other',
      name: `其他（${rest.length} 個地盤）`,
      totalHkd: rest.reduce((sum, item) => sum + item.totalHkd, 0),
      count: rest.reduce((sum, item) => sum + item.count, 0),
    })
  }
  return unspecified ? [...head, unspecified] : head
}

/** 日曆表頭，週日起算。 */
export const weekdays = ['日', '一', '二', '三', '四', '五', '六'] as const

/** 金額千分位 + 2 位小數，不走瀏覽器 locale。 */
export function formatHkd(amount: number): string {
  const fixed = Math.abs(amount).toFixed(2)
  const [whole, fraction] = fixed.split('.')
  const grouped = whole.replace(/\B(?=(\d{3})+(?!\d))/g, ',')
  return `${amount < 0 ? '-' : ''}${grouped}.${fraction}`
}
