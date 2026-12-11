import request from './request'
import type { PagedResult } from './system'

export interface VariationOrderDto {
  id: string
  version: string
  siteCategoryDictId: string
  siteName: string
  sitePath: string
  eventAt: string | null
  beforeAt: string | null
  afterAt: string | null
  beforePhotoId: string | null
  afterPhotoId: string | null
  remark: string | null
  laborDays: number | null
  createdAt: string
}

/** 列表一行：後端列表回應不含 beforeAt / afterAt，只有詳情接口才有。 */
export type VariationOrderListDto = Omit<VariationOrderDto, 'beforeAt' | 'afterAt'>

export interface VariationOrderQuery {
  siteCategoryId?: string
  startAt?: string
  endAt?: string
}

export interface SaveVariationOrder {
  siteCategoryDictId: string
  eventAt: string | null
  beforeAt?: string | null
  afterAt?: string | null
  beforePhotoId: string | null
  afterPhotoId: string | null
  remark: string | null
  laborDays: number | null
}

export interface UpdateVariationOrder extends SaveVariationOrder { version: string }

export interface VariationOrderExportItem {
  id: string
  eventAt: string | null
  beforePhotoId: string | null
  afterPhotoId: string | null
  remark: string | null
  laborDays: number | null
  siteName: string
  sitePath: string
}

export interface VariationOrderExport {
  siteCategoryDictId: string
  siteName: string
  sitePath: string
  items: VariationOrderExportItem[]
}

export async function listVariationOrders(query: VariationOrderQuery, page = 1, pageSize = 20): Promise<PagedResult<VariationOrderListDto>> {
  return (await request.get('/variation-orders', { params: { ...query, page, pageSize } })) as PagedResult<VariationOrderListDto>
}
export async function getVariationOrder(id: string): Promise<VariationOrderDto> {
  return (await request.get(`/variation-orders/${id}`)) as VariationOrderDto
}
export async function createVariationOrder(payload: SaveVariationOrder): Promise<VariationOrderDto> {
  return (await request.post('/variation-orders', payload)) as VariationOrderDto
}
export async function updateVariationOrder(id: string, payload: UpdateVariationOrder): Promise<VariationOrderDto> {
  return (await request.put(`/variation-orders/${id}`, payload)) as VariationOrderDto
}
export async function deleteVariationOrder(id: string): Promise<void> {
  await request.delete(`/variation-orders/${id}`)
}
export async function variationOrdersForExport(query: { siteCategoryId: string; startAt?: string; endAt?: string }): Promise<VariationOrderExport> {
  return (await request.get('/variation-orders/for-export', { params: query })) as VariationOrderExport
}
