/**
 * 工作台支出儀表盤的純函數檢查：月份區間、日曆補格、Top-N 合併、環比文案、千分位。
 * 跑法：pnpm -C frontend run check
 *
 * 用 Node 原生型別剝離直接 import src/utils/dashboard.ts，不引入測試框架。
 */
import {
  addMonths,
  buildCalendarCells,
  formatChange,
  formatHkd,
  mergeTopCategories,
  mergeTopSites,
  monthLabel,
  monthRange,
  topSites,
  weekdays,
} from '../src/utils/dashboard.ts'

let checks = 0
function check(condition: boolean, message: string) {
  if (!condition) throw new Error(message)
  checks++
}

// 月份區間：2 月平年 28 天、閏年 29 天、12 月 31 天
check(monthRange('2026-02').start === '2026-02-01' && monthRange('2026-02').end === '2026-02-28', 'feb end')
check(monthRange('2024-02').end === '2024-02-29', 'leap feb end')
check(monthRange('2026-12').end === '2026-12-31', 'dec end')
check(monthRange('2026-04').end === '2026-04-30', 'april end')
check(addMonths('2026-01', -1) === '2025-12' && addMonths('2026-12', 1) === '2027-01', 'month arithmetic')
check(addMonths('2026-03', -12) === '2025-03', 'month arithmetic across a year')

function throws(run: () => unknown, message: string) {
  try {
    run()
  } catch {
    return true
  }
  throw new Error(message)
}
check(throws(() => addMonths('2026-13', 0), 'month 13 must be rejected'), 'month 13 rejected')
check(throws(() => addMonths('1999-12', 0), 'year before 2000 must be rejected'), 'month before 2000 rejected')
check(throws(() => addMonths('2026-00', 0), 'month 00 must be rejected'), 'month 00 rejected')
check(monthLabel('2026-12') === '2026年12月' && monthLabel('2026-01') === '2026年1月', 'month label')

// 2026-12-01 是週二 → 前置 2 格（週日起算）
const cells = buildCalendarCells('2026-12', [{ date: '2026-12-05', totalHkd: 12.5, count: 1 }])
check(cells.length === 2 + 31, 'calendar cells padded')
check(cells[0].date === null && cells[1].date === null, 'leading blanks')
check(cells[2].date === '2026-12-01' && cells[2].amount === 0 && cells[2].day === 1, 'first day')
check(cells[6].date === '2026-12-05' && cells[6].amount === 12.5 && cells[6].count === 1, 'amount mapped')
// 2026-11-01 是週日 → 不放假格；2026-02 是 28 格
check(buildCalendarCells('2026-11', []).length === 30 && buildCalendarCells('2026-11', [])[0].date === '2026-11-01', 'no blanks when month starts on sunday')
check(buildCalendarCells('2026-02', []).length === 28, 'february cells')

// 分類排行：10 類 → 前 7 保留（100+99+…+94 = 679），其餘 3 類合併成「其他」(93+92+91 = 276)
const merged = mergeTopCategories(
  Array.from({ length: 10 }, (_, i) => ({ dictId: `d${i}`, name: `c${i}`, totalHkd: 100 - i, count: 1, share: 0.1 })),
)
check(merged.length === 8, 'top7 + other')
check(merged[7].dictId === 'other' && merged[7].name === '其他' && merged[7].totalHkd === 276, 'other aggregates the rest')
check(merged[7].count === 3, 'other counts the rest')
check(mergeTopCategories([]).length === 0, 'empty categories')
check(mergeTopCategories(
  Array.from({ length: 3 }, (_, i) => ({ dictId: `d${i}`, name: `c${i}`, totalHkd: 1, count: 1, share: 0.33 })),
).length === 3, 'no other bucket when under the limit')

check(formatChange(120, 100) === '+20.0%', 'change up')
check(formatChange(80, 100) === '-20.0%', 'change down')
check(formatChange(100, 100) === '0.0%', 'change flat')
check(formatChange(80, null) === '—', 'change no base')
check(formatChange(80, 0) === '—', 'change zero base')

check(topSites([
  { dictId: null, name: '未指定', totalHkd: 9, count: 1 },
  { dictId: 'a', name: 'A', totalHkd: 5, count: 1 },
  { dictId: 'b', name: 'B', totalHkd: 7, count: 1 },
]).map((site) => site.name).join(',') === 'B,A,未指定', 'unspecified last')
check(topSites(Array.from({ length: 12 }, (_, i) => ({
  dictId: `s${i}`, name: `s${i}`, totalHkd: 12 - i, count: 1,
}))).length === 10, 'top sites capped at 10')
check(topSites([{ dictId: 'a', name: 'A', totalHkd: 0, count: 0 }]).length === 0, 'zero-spend sites hidden')

check(formatHkd(1234.5) === '1,234.50' && formatHkd(0) === '0.00', 'hkd formatting')
check(formatHkd(-9876.54) === '-9,876.54', 'negative hkd formatting')

// 未指定金額小：正常按金額排序（不因未指定就優先）
const smallUnspecified = [
  { dictId: null, name: '未指定', totalHkd: 1, count: 1 },
  { dictId: 'a', name: 'A', totalHkd: 900, count: 1 },
]
check(topSites(smallUnspecified).map((item) => item.name).join() === 'A,未指定', 'site ranking by amount')

// 未指定金額比所有人都高也要壓在最後（不參與前 9 名，擠進合併桶）
const bigUnspecified = [
  { dictId: null, name: '未指定', totalHkd: 9999, count: 1 },
  ...Array.from({ length: 12 }, (_, i) => ({ dictId: `s${i}`, name: `S${i}`, totalHkd: 100 + i, count: 1 })),
]
const ranked = mergeTopSites(bigUnspecified)
check(ranked.length === 11, 'site merge keeps 9 + other + unspecified')
check(ranked[ranked.length - 1].name === '未指定', 'unspecified pinned last after merge')
check(ranked[9].dictId === 'other' && ranked[9].name === '其他（3 個地盤）', 'site other label')
check(ranked[9].totalHkd === 100 + 101 + 102, 'site other aggregates the rest')
check(mergeTopSites([{ dictId: 'a', name: 'A', totalHkd: 1, count: 1 }]).length === 1, 'site merge passthrough')
check(weekdays.join('') === '日一二三四五六', 'weekday header starts on sunday')

console.log(`PASS: ${checks} dashboard checks`)
