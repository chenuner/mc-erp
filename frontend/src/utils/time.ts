/**
 * 全站統一時間：一律按 **北京時間（UTC+08:00）** 顯示與輸入，不跟瀏覽器時區走。
 * 後端時間都是絕對時刻（UTC / timestamptz），前端只負責轉成業務時區。
 * 顯示格式只有兩種：日期 `YYYY-MM-DD`、日期時間 `YYYY-MM-DD HH:mm:ss`（見 specs/design-system.md）。
 * 用固定 offset 位移，不用 `Date#getHours()` 這類本地方法。
 */

/** 業務時區偏移：北京時間 = UTC+08:00。 */
export const BEIJING_OFFSET_MS = 8 * 60 * 60 * 1000

const pad = (n: number) => String(n).padStart(2, '0')

/** 北京時間的年月日時分秒。 */
export function beijingParts(value: Date | string | number) {
  const shifted = new Date(new Date(value).getTime() + BEIJING_OFFSET_MS)
  return {
    year: shifted.getUTCFullYear(),
    month: shifted.getUTCMonth() + 1,
    day: shifted.getUTCDate(),
    hour: shifted.getUTCHours(),
    minute: shifted.getUTCMinutes(),
    second: shifted.getUTCSeconds(),
    weekday: shifted.getUTCDay(),
  }
}

/** 北京時間 `YYYY-MM-DD`；空值回空字串。 */
export function formatBeijingDate(value: Date | string | number | null): string {
  if (value == null) return ''
  const p = beijingParts(value)
  return `${p.year}-${pad(p.month)}-${pad(p.day)}`
}

/** 北京時間 `YYYY-MM-DD HH:mm:ss`；空值回 `—`。 */
export function formatBeijingDateTime(value: Date | string | number | null): string {
  if (value == null) return '—'
  const p = beijingParts(value)
  return `${p.year}-${pad(p.month)}-${pad(p.day)} ${pad(p.hour)}:${pad(p.minute)}:${pad(p.second)}`
}

/** 北京時間牆上時鐘 `Date` → 真實 UTC `Date`（只取年月日時分秒）。 */
export function fromBeijingLocal(date: Date): Date {
  return new Date(Date.UTC(date.getFullYear(), date.getMonth(), date.getDate(),
    date.getHours(), date.getMinutes(), date.getSeconds()) - BEIJING_OFFSET_MS)
}

/** 北京時間 `YYYY-MM-DD` 的當天 00:00（UTC 時刻）。 */
export function beijingDayStart(date: string): Date {
  return new Date(`${date}T00:00:00+08:00`)
}

/** 北京時間日期字串加天數，回 `YYYY-MM-DD`。 */
export function addBeijingDays(date: string, days: number): string {
  const start = new Date(`${date}T00:00:00Z`)
  start.setUTCDate(start.getUTCDate() + days)
  return `${start.getUTCFullYear()}-${pad(start.getUTCMonth() + 1)}-${pad(start.getUTCDate())}`
}
