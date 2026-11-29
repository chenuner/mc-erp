/**
 * 圖片壓縮（純 Canvas，不引入第三方庫：specs/tech-stack.md 沒列的依賴不能用）。
 *
 * 三條路徑共用同一個出口：
 * - 會計票據：`cropImage` 裁完的畫布交給 `compressCanvas`（目標 1.5 MB）
 * - 考勤卡：`compressAttendanceCard`，保住原始像素、只降質量（OCR 的小字不能糊）
 * - 文件庫：`compressStorageImage`，長邊 2560、目標 600 KB
 *
 * 原則：
 * 1. 全倉庫只有這裡編碼 JPEG：不存在「拿上一次的 JPEG 再編一次」的世代損失。
 * 2. 原圖已達標就原樣返回（0 次編碼），重複上傳不會被二次壓。
 * 3. 先降質量、再縮尺寸：像素尺寸是 OCR 精度的命根子，能不動就不動。
 * 4. 輸出永遠是 JPEG，畫布一律先填白底，透明 PNG 不會變黑。
 */

/** 後端單圖上限（`Common/Files/UploadLimits.ImageBytes`）：票據原圖與考勤卡共用。 */
export const MAX_UPLOAD_BYTES = 4 * 1024 * 1024

/** 票據：裁剪後目標 1.5 MB，質量下限 0.8（再低小字開始掉筆畫）。 */
export const RECEIPT_TARGET_BYTES = 1.5 * 1024 * 1024
export const RECEIPT_MIN_QUALITY = 0.8

/** 考勤卡：不縮尺寸（OCR 要看清印刷小字），只降質量，目標 2 MB。 */
export const CARD_TARGET_BYTES = 2 * 1024 * 1024
export const CARD_MIN_QUALITY = 0.8

/** 文件庫照片：人眼觀看為主，長邊 2560、目標 600 KB。 */
export const STORAGE_TARGET_BYTES = 600 * 1024
export const STORAGE_MAX_EDGE = 2560
export const STORAGE_MIN_QUALITY = 0.7

/** 起始質量：超過沒必要（文件幾乎不會變小），低於 0.92 又白白多損一代。 */
const MAX_QUALITY = 0.92

export interface CompressOptions {
  /** 目標體積（bytes）；原圖已達標就直接放過，不編碼。 */
  targetBytes: number
  /** 質量下限：降到這裡還超標就縮尺寸（考勤卡會直接失敗提示，不縮）。 */
  minQuality: number
  /** 長邊上限；不傳代表永遠不縮尺寸。 */
  maxEdge?: number
}

export interface CompressResult {
  blob: Blob
  width: number
  height: number
  /** 有沒有真的重新編碼；false 代表原圖達標、原樣返回。 */
  compressed: boolean
}

export interface EncodedImage {
  blob: Blob
  width: number
  height: number
}

const clampMin1 = (value: number) => Math.max(1, Math.round(value))

/** 等比縮到 maxEdge 以內；maxEdge 缺省或原圖更小就回原尺寸。純函數，`check-crop.ts` 有測。 */
export function fitDimensions(width: number, height: number, maxEdge?: number) {
  const longer = Math.max(width, height)
  if (!maxEdge || longer <= maxEdge) return { width, height }
  const scale = maxEdge / longer
  return { width: clampMin1(width * scale), height: clampMin1(height * scale) }
}

/** 瀏覽器認得、而且值得重新編碼的圖片類型（PNG 無損，重編可能反而變大，不碰）。 */
export function isCompressibleJpeg(contentType: string) {
  return contentType === 'image/jpeg' || contentType === 'image/jpg'
}

interface DecodedImage {
  source: CanvasImageSource
  width: number
  height: number
  /** 用完要放掉；沒有 ImageBitmap 的舊瀏覽器是空操作。 */
  close: () => void
}

/** 解碼一張圖並按 EXIF 轉正；瀏覽器沒有 ImageBitmap 時退回 <img>（現代瀏覽器同樣會轉正）。 */
export async function decodeImage(file: Blob): Promise<DecodedImage> {
  if (typeof createImageBitmap === 'function') {
    const bitmap = await createImageBitmap(file, { imageOrientation: 'from-image' })
    return { source: bitmap, width: bitmap.width, height: bitmap.height, close: () => bitmap.close() }
  }
  const url = URL.createObjectURL(file)
  try {
    const image = await new Promise<HTMLImageElement>((resolve, reject) => {
      const element = new Image()
      element.onload = () => resolve(element)
      element.onerror = () => reject(new Error('無法讀取圖片'))
      element.src = url
    })
    return { source: image, width: image.naturalWidth, height: image.naturalHeight, close: () => {} }
  } finally {
    URL.revokeObjectURL(url)
  }
}

function createCanvas(width: number, height: number, white: boolean) {
  const canvas = document.createElement('canvas')
  canvas.width = width
  canvas.height = height
  const context = canvas.getContext('2d')
  if (!context) throw new Error('瀏覽器不支援圖片壓縮')
  if (white) {
    // JPEG 沒有透明通道，不先填白底的話透明區編碼出來是黑的
    context.fillStyle = '#ffffff'
    context.fillRect(0, 0, width, height)
  }
  context.imageSmoothingQuality = 'high'
  return { canvas, context }
}

/** 整圖等比畫到新畫布；一次縮超過一半會出鋸齒，先逐步減半再落目標尺寸。 */
export function drawScaled(
  source: CanvasImageSource,
  sourceWidth: number,
  sourceHeight: number,
  width: number,
  height: number,
  white = false,
): HTMLCanvasElement {
  const { canvas, context } = createCanvas(width, height, white)
  let current: CanvasImageSource = source
  let currentWidth = sourceWidth
  let currentHeight = sourceHeight
  while (currentWidth >= width * 2 && currentHeight >= height * 2) {
    const halfWidth = Math.max(width, Math.round(currentWidth / 2))
    const halfHeight = Math.max(height, Math.round(currentHeight / 2))
    const step = createCanvas(halfWidth, halfHeight, false)
    step.context.drawImage(current, 0, 0, halfWidth, halfHeight)
    current = step.canvas
    currentWidth = halfWidth
    currentHeight = halfHeight
  }
  context.drawImage(current, 0, 0, width, height)
  return canvas
}

/** 按原圖像素裁一塊到新畫布（不縮放），給票據用。 */
export function cropCanvas(
  source: CanvasImageSource,
  sx: number,
  sy: number,
  width: number,
  height: number,
  white = false,
): HTMLCanvasElement {
  const { canvas, context } = createCanvas(width, height, white)
  context.drawImage(source, sx, sy, width, height, 0, 0, width, height)
  return canvas
}

function toJpeg(canvas: HTMLCanvasElement, quality: number): Promise<Blob> {
  return new Promise((resolve, reject) => {
    canvas.toBlob(blob => blob ? resolve(blob) : reject(new Error('圖片輸出失敗')), 'image/jpeg', quality)
  })
}

/** 二分質量：在 [minQuality, 0.92] 裡找塞得進目標、又盡量高的那一檔；minQuality 都塞不進就回 null。 */
async function fitUnderTarget(canvas: HTMLCanvasElement, targetBytes: number, minQuality: number): Promise<Blob | null> {
  const floor = await toJpeg(canvas, minQuality)
  if (floor.size > targetBytes) return null
  const best = await toJpeg(canvas, MAX_QUALITY)
  if (best.size <= targetBytes) return best

  let low = minQuality
  let high = MAX_QUALITY
  let result = floor
  // 5 次左右就收斂到 0.02 以內，比逐檔試快得多（手機上一次 toBlob 要幾百毫秒）
  while (high - low > 0.02) {
    const quality = (low + high) / 2
    const blob = await toJpeg(canvas, quality)
    if (blob.size <= targetBytes) {
      result = blob
      low = quality
    } else {
      high = quality
    }
  }
  return result
}

/** 質量降到下限仍超標才縮尺寸（每輪 ×0.85），畫布必須已經是白底的。 */
export async function compressCanvas(canvas: HTMLCanvasElement, options: CompressOptions): Promise<EncodedImage> {
  let current = canvas
  for (let round = 0; round < 4; round++) {
    const fitted = await fitUnderTarget(current, options.targetBytes, options.minQuality)
    if (fitted) return { blob: fitted, width: current.width, height: current.height }
    const longer = Math.max(current.width, current.height)
    if (longer <= 1080) break
    current = drawScaled(current, current.width, current.height,
      Math.round(current.width * 0.85), Math.round(current.height * 0.85), true)
  }
  throw new Error('圖片過大，壓縮後仍超過上限，請重新選擇')
}

/** 解碼 → 按需縮尺寸 → 壓到目標體積。 */
export async function compressImage(file: Blob, options: CompressOptions): Promise<CompressResult> {
  // 沒有尺寸上限時，本來就夠小的直接放過，連解碼都省掉
  if (!options.maxEdge && file.size <= options.targetBytes) {
    return { blob: file, width: 0, height: 0, compressed: false }
  }
  const decoded = await decodeImage(file)
  try {
    const target = fitDimensions(decoded.width, decoded.height, options.maxEdge)
    const resized = target.width !== decoded.width || target.height !== decoded.height
    if (!resized && file.size <= options.targetBytes) {
      return { blob: file, width: decoded.width, height: decoded.height, compressed: false }
    }
    const canvas = drawScaled(decoded.source, decoded.width, decoded.height, target.width, target.height, true)
    const encoded = await compressCanvas(canvas, options)
    return { ...encoded, compressed: true }
  } finally {
    decoded.close()
  }
}

/** 壓縮會把副檔名換成 .jpg（PNG 轉 JPEG 時用）。 */
export function jpegFileName(name: string) {
  const base = name.replace(/\.[^.]+$/, '').trim() || 'image'
  return `${base}.jpg`
}

/**
 * 文件庫上傳前處理：只壓 JPEG 照片（長邊 2560、目標 600 KB）。
 * PNG / PDF / Office / 壓縮包原樣通過——文件庫存的是用戶交上來的原件，不替他改格式。
 */
export async function compressStorageImage(file: File): Promise<File> {
  if (!isCompressibleJpeg(file.type) || file.size <= STORAGE_TARGET_BYTES) return file
  const result = await compressImage(file, {
    targetBytes: STORAGE_TARGET_BYTES,
    minQuality: STORAGE_MIN_QUALITY,
    maxEdge: STORAGE_MAX_EDGE,
  })
  if (!result.compressed) return file
  return new File([result.blob], jpegFileName(file.name), { type: 'image/jpeg', lastModified: Date.now() })
}

/**
 * 考勤卡上傳前處理：**不縮尺寸**，只降質量（OCR 的小字優先）。
 * 原圖已經夠小就一個像素都不動；超過目標才會重新編碼成 JPEG。
 */
export async function compressAttendanceCard(file: File): Promise<File> {
  const image = file.type === 'image/jpeg' || file.type === 'image/jpg' || file.type === 'image/png'
  if (!image || file.size <= CARD_TARGET_BYTES) return file
  const result = await compressImage(file, { targetBytes: CARD_TARGET_BYTES, minQuality: CARD_MIN_QUALITY })
  if (!result.compressed) return file
  return new File([result.blob], jpegFileName(file.name), { type: 'image/jpeg', lastModified: Date.now() })
}

/** 票據「超級壓縮」：識別結果已經存下來之後，用低清版替換原圖省空間。 */
export const SUPER_RECEIPT_TARGET_BYTES = 400 * 1024
export const SUPER_RECEIPT_MAX_EDGE = 2400
export const SUPER_RECEIPT_MIN_QUALITY = 0.55

/**
 * 票據「超級壓縮」：不管原圖多大都重新編碼成 JPEG（長邊 2400、目標 400 KB）。
 * 這是「已識別票據」的歸檔圖，人眼看得清、OCR 不再要求精度；調用方負責告知風險。
 */
export async function superCompressReceipt(file: Blob, name: string): Promise<File> {
  const decoded = await decodeImage(file)
  try {
    const target = fitDimensions(decoded.width, decoded.height, SUPER_RECEIPT_MAX_EDGE)
    const canvas = drawScaled(decoded.source, decoded.width, decoded.height, target.width, target.height, true)
    const encoded = await compressCanvas(canvas, {
      targetBytes: SUPER_RECEIPT_TARGET_BYTES,
      minQuality: SUPER_RECEIPT_MIN_QUALITY,
    })
    return new File([encoded.blob], jpegFileName(name), { type: 'image/jpeg', lastModified: Date.now() })
  } finally {
    decoded.close()
  }
}
