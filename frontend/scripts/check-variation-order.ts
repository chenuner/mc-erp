/**
 * 變更單列印分頁 + 時間格式的純函數檢查（不依賴 DOM）。
 * 跑法：pnpm -C frontend run check
 */
import { paginateVariationOrder, addDays, dayStartIso, formatDateTime } from '../src/utils/variationOrderPrint.ts'

let checks = 0
function check(condition: boolean, message: string) {
  if (!condition) throw new Error(message)
  checks++
}
const rows = (n: number) => Array.from({ length: n }, (_, index) => ({ id: String(index) }))

check(paginateVariationOrder(rows(0)).length === 0, '0 rows -> 0 pages')
check(paginateVariationOrder(rows(1)).length === 1, '1 row -> 1 page')
check(paginateVariationOrder(rows(2)).length === 2, '2 rows -> 2 pages (signature page)')
check(paginateVariationOrder(rows(3)).length === 2, '3 rows -> 2 pages')
check(paginateVariationOrder(rows(4)).length === 3, '4 rows -> 3 pages')
check(paginateVariationOrder(rows(5)).length === 3, '5 rows -> 3 pages')
const two = paginateVariationOrder(rows(2))
check(two[0].rows.length === 2 && two[0].showSummary === false, 'full first page has no summary')
check(two[1].rows.length === 0 && two[1].showSummary === true, 'full last page gets signature page')
const three = paginateVariationOrder(rows(3))
check(three[1].rows.length === 1 && three[1].showSummary === true, 'one-row last page carries summary')

// 時間一律北京時間 `YYYY-MM-DD HH:mm:ss`：跨午夜不能顯示成 16:00、「下午 12:00」或露別的精度
check(formatDateTime('2025-05-02T16:00:00Z') === '2025-05-03 00:00:00', 'UTC 16:00 -> Beijing next-day midnight')
check(formatDateTime('2025-05-03T04:00:00Z') === '2025-05-03 12:00:00', 'UTC 04:00 -> Beijing noon with seconds')
check(formatDateTime('2025-05-02T15:59:59Z') === '2025-05-02 23:59:59', 'just before Beijing midnight stays same day')
check(formatDateTime(null) === '—', 'null -> dash')
check(dayStartIso('2025-05-03') === '2025-05-02T16:00:00.000Z', 'Beijing day start -> previous-day 16:00Z')
check(addDays('2025-12-31', 1) === '2026-01-01', 'addDays crosses year')
check(addDays('2024-02-28', 1) === '2024-02-29', 'addDays respects leap day')
console.log(`PASS: ${checks} variation order print pagination checks`)
