export interface VariationOrderPrintPage<T> {
  rows: T[]
  showSummary: boolean
}

/** 本地日期加天數：用本地時間建 Date，避免 `new Date('yyyy-MM-dd')` 的 UTC 偏移。 */
export function addDays(date: string, days: number): string {
  const next = new Date(`${date}T00:00:00`)
  next.setDate(next.getDate() + days)
  return `${next.getFullYear()}-${String(next.getMonth() + 1).padStart(2, '0')}-${String(next.getDate()).padStart(2, '0')}`
}

/** 香港時間當天 00:00 轉 ISO；後端按 UTC 比較。 */
export function dayStartIso(date: string): string {
  return new Date(`${date}T00:00:00+08:00`).toISOString()
}

const dateTimeFormat = new Intl.DateTimeFormat('zh-HK', { dateStyle: 'medium', timeStyle: 'short' })

export function formatDateTime(value: string | null): string {
  return value ? dateTimeFormat.format(new Date(value)) : '—'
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
