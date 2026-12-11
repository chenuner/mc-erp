/**
 * 變更單列印分頁的純函數檢查（不依賴 DOM）。
 * 跑法：pnpm -C frontend run check
 */
import { paginateVariationOrder } from '../src/utils/variationOrderPrint.ts'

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
console.log(`PASS: ${checks} variation order print pagination checks`)
