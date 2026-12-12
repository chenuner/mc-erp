import request from './request'

export interface SysDictDto {
  id: string
  groupName: string
  label: string
  value: string
  sort: number
  enabled: boolean
  remark: string | null
  /** 上級字典項 ID；null 表示頂層（例如地盤「牛房」底下的「一樓」） */
  parentId: string | null
}

export interface SysDictGroupDto {
  id: string
  code: string
  name: string
  sort: number
  remark: string | null
  isSystem: boolean
  itemCount: number
  enabledCount: number
}

export interface PagedResult<T> {
  items: T[]
  total: number
  page: number
  pageSize: number
}

export interface CreateSysDictRequest {
  groupName: string
  label: string
  /** 留空時後端會自動生成 1、2、3… 的識別碼（有上級時為 1.1、1.2…） */
  value?: string
  sort?: number
  enabled?: boolean
  remark?: string | null
  /** 上級字典項 ID，省略為頂層 */
  parentId?: string | null
}

export interface CreateSysDictGroupRequest {
  name: string
  code?: string
  sort?: number
  remark?: string | null
}

export interface UpdateSysDictGroupRequest {
  name?: string
  sort?: number
  remark?: string | null
}

export async function listSysDictGroups(): Promise<SysDictGroupDto[]> {
  return (await request.get('/system/dict-groups')) as SysDictGroupDto[]
}

export async function createSysDictGroup(payload: CreateSysDictGroupRequest): Promise<SysDictGroupDto> {
  return (await request.post('/system/dict-groups', payload)) as SysDictGroupDto
}

export async function updateSysDictGroup(id: string, payload: UpdateSysDictGroupRequest): Promise<void> {
  await request.put(`/system/dict-groups/${id}`, payload)
}

export async function deleteSysDictGroup(id: string): Promise<void> {
  await request.delete(`/system/dict-groups/${id}`)
}

export async function listSysDicts(page = 1, pageSize = 20): Promise<PagedResult<SysDictDto>> {
  return (await request.get('/system/dicts', { params: { page, pageSize } })) as PagedResult<SysDictDto>
}

export async function listSysDictsByGroup(groupName: string): Promise<SysDictDto[]> {
  return (await request.get(`/system/dicts/group/${encodeURIComponent(groupName)}`)) as SysDictDto[]
}

export async function createSysDict(payload: CreateSysDictRequest): Promise<SysDictDto> {
  return (await request.post('/system/dicts', payload)) as SysDictDto
}

export async function updateSysDict(
  id: string,
  payload: Partial<Omit<CreateSysDictRequest, 'groupName'>>,
): Promise<SysDictDto> {
  return (await request.put(`/system/dicts/${id}`, payload)) as SysDictDto
}

export async function reorderSysDicts(groupName: string, ids: string[]): Promise<SysDictDto[]> {
  return (await request.put('/system/dicts/reorder', { groupName, ids })) as SysDictDto[]
}

export async function deleteSysDict(id: string): Promise<void> {
  await request.delete(`/system/dicts/${id}`)
}

/** 法定假日 = 勞工假；公眾假日 = 公司可自行決定是否跟隨。 */
export type HolidayKind = 'statutory' | 'public'
/** ical = 由 1823 同步；manual = 手工新增或冬節。 */
export type HolidaySource = 'ical' | 'manual'

export interface HolidayDto {
  id: string
  date: string
  name: string
  kind: HolidayKind
  enabled: boolean
  source: HolidaySource
}

export interface HolidayRequest {
  date: string
  name: string
  enabled?: boolean
}

export interface SyncHolidaysRequest {
  year: number
  useWinterSolstice: boolean
  winterSolsticeDate?: string | null
}

export interface SyncHolidaysResult {
  inserted: number
  expired: number
  warnings: string[]
  holidays: HolidayDto[]
}

export async function listHolidays(year: number): Promise<HolidayDto[]> {
  return (await request.get('/system/holidays', { params: { year } })) as HolidayDto[]
}

export async function syncHolidays(payload: SyncHolidaysRequest): Promise<SyncHolidaysResult> {
  return (await request.post('/system/holidays/sync', payload)) as SyncHolidaysResult
}

export interface HolidaySettings {
  year: number
  useWinterSolstice: boolean
  winterSolsticeDate: string | null
}

export async function getHolidaySettings(year: number): Promise<HolidaySettings> {
  return (await request.get('/system/holidays/settings', { params: { year } })) as HolidaySettings
}

export async function saveHolidaySettings(payload: HolidaySettings): Promise<HolidaySettings> {
  return (await request.put('/system/holidays/settings', payload)) as HolidaySettings
}

export async function createHoliday(payload: HolidayRequest): Promise<HolidayDto> {
  return (await request.post('/system/holidays', payload)) as HolidayDto
}

export async function updateHoliday(id: string, payload: HolidayRequest): Promise<HolidayDto> {
  return (await request.put(`/system/holidays/${id}`, payload)) as HolidayDto
}

export async function deleteHoliday(id: string): Promise<void> {
  await request.delete(`/system/holidays/${id}`)
}

/** 共用設定值只有兩種：文字，或 SystemDocumentAsset 字典項指向的圖片檔 id。 */
export const TYPES = ['text', 'file'] as const
export type SettingKind = (typeof TYPES)[number]

export interface SystemSettingItem {
  key: string
  label: string
  groupCode: string
  value: string | null
  kind: SettingKind
  maxLength: number
  fileTypeId: string | null
}

export interface SystemSettingsResponse {
  settings: SystemSettingItem[]
}

/** raw 設定：需要看「有沒有真的存過」時用；文字空值原樣回傳，不補預設。 */
export async function getSystemSettings(): Promise<SystemSettingItem[]> {
  const data = (await request.get('/system/settings')) as SystemSettingsResponse
  return data.settings
}

/** effective 設定：設定頁與列印頁用；文字空值已由後端補預設，圖片不補。 */
export async function getEffectiveSystemSettings(): Promise<SystemSettingItem[]> {
  const data = (await request.get('/system/settings/effective')) as SystemSettingsResponse
  return data.settings
}

/** PUT 只改有帶的 key；null/空字串代表清除。頁面成功後自行重載 raw 清單。 */
export async function updateSystemSettings(settings: Record<string, string | null>): Promise<void> {
  await request.put('/system/settings', { values: settings })
}

/** 匯率一列：1 單位 Currency = RateToHkd 港元。 */
export interface ExchangeRateRow {
  date: string
  currency: string
  rateToHkd: number
  source: string
  fetchedAt: string
}

export interface ExchangeRateListResponse {
  items: ExchangeRateRow[]
  pendingReceipts: number
  lastFetchedAt: string | null
}

/** 手動同步結果：stored 是新寫入、skipped 是已存在、failedDays 是整幣種抓取失敗的天數。 */
export interface SyncExchangeRatesResult {
  stored: number
  skipped: number
  failedDays: number
}

/** 回填結果：updated 已補、stillPending 仍缺、failed 匯率拿不到。 */
export interface BackfillHkdResult {
  updated: number
  stillPending: number
  failed: number
}

export async function listExchangeRates(params: {
  from: string
  to: string
  currency?: string
}): Promise<ExchangeRateListResponse> {
  return (await request.get('/system/exchange-rates', { params })) as ExchangeRateListResponse
}

export async function syncExchangeRates(payload: { from: string; to: string }): Promise<SyncExchangeRatesResult> {
  return (await request.post('/system/exchange-rates/sync', payload)) as SyncExchangeRatesResult
}

export async function backfillReceiptHkd(payload: { from?: string; to?: string }): Promise<BackfillHkdResult> {
  // 後端一次最多回填 2 萬張，可能超過全域 15 秒；上限由後端控制，這裡不設 timeout
  return (await request.post('/system/exchange-rates/backfill', payload, { timeout: 0 })) as BackfillHkdResult
}
