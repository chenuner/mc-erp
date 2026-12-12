/**
 * 變更單列印／列表的時間格式：一律北京時間，格式 `YYYY-MM-DD HH:mm:ss`。
 */
import { addBeijingDays, beijingDayStart, formatBeijingDateTime } from './time.ts'

export interface VariationOrderPrintPage<T> {
  rows: T[]
  showSummary: boolean
}

/** 北京時間日期字串（`YYYY-MM-DD`）加天數。 */
export function addDays(date: string, days: number): string {
  return addBeijingDays(date, days)
}

/** 北京時間當天 00:00 轉 ISO；後端按 UTC 比較。 */
export function dayStartIso(date: string): string {
  return beijingDayStart(date).toISOString()
}

/** 北京時間 `YYYY-MM-DD HH:mm:ss`；空值回 `—`。 */
export function formatDateTime(value: string | null): string {
  return formatBeijingDateTime(value)
}

/** 每頁 rowsPerPage 行；最後一頁剛好滿行時，追加一頁 0 行的簽名頁。0 行回空陣列。 */
export function paginateVariationOrder<T>(items: T[], rowsPerPage = 2): VariationOrderPrintPage<T>[] {
  if (items.length === 0) return []
  const pages: VariationOrderPrintPage<T>[] = []
  for (let index = 0; index < items.length; index += rowsPerPage) {
    pages.push({ rows: items.slice(index, index + rowsPerPage), showSummary: false })
  }
  const last = pages[pages.length - 1]
  if (last.rows.length === rowsPerPage) pages.push({ rows: [], showSummary: true })
  else last.showSummary = true
  return pages
}
