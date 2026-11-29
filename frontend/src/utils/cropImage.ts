/**
 * 圖片裁剪工具（會計票據原圖用）。
 *
 * 純 Canvas + ImageBitmap，不引入任何裁剪庫（specs/tech-stack.md 未列出的依賴不能用）。
 * 流程：解碼（手機照片按 EXIF 自動轉正）→ 產生預覽用的縮圖 → 使用者拉框 →
 * 按原圖像素裁切 → 交給 `imageCompress` 一次編碼成 JPEG（目標 1.5 MB）。
 *
 * 解碼 / 畫布 / 編碼都在 `imageCompress.ts`：全站只有一個 JPEG 出口，
 * 所以不存在「裁完再壓一次」的重複壓縮。
 */

import {
  compressCanvas,
  cropCanvas,
  decodeImage,
  drawScaled,
  fitDimensions,
  RECEIPT_MIN_QUALITY,
  RECEIPT_TARGET_BYTES,
} from './imageCompress.ts'

export { MAX_UPLOAD_BYTES } from './imageCompress.ts'

/** 矩形：x / y / width / height 都用同一套座標系（原圖像素或預覽像素，看呼叫處）。 */
export interface CropRect {
  x: number
  y: number
  width: number
  height: number
}

export interface CropResult {
  blob: Blob
  width: number
  height: number
}

export interface LoadedImage {
  /** 已按 EXIF 方向轉正；用完要 bitmap.close()。 */
  bitmap: ImageBitmap
  /** 原圖寬高（轉正後）。 */
  width: number
  height: number
  /** 預覽用的縮圖（等比縮到 maxEdge 以內），裁剪框在它上面拖。 */
  preview: HTMLCanvasElement
}

const clamp = (value: number, min: number, max: number) => Math.min(Math.max(value, min), max)

/**
 * 把矩形夾回圖片邊界並取整。
 * 先夾左上角，再讓寬高不超出右 / 下邊，所以任何輸入都回得出合法的整數區域。
 */
export function clampRect(rect: CropRect, width: number, height: number): CropRect {
  const x = clamp(Math.round(rect.x), 0, Math.max(0, width - 1))
  const y = clamp(Math.round(rect.y), 0, Math.max(0, height - 1))
  const right = clamp(Math.round(rect.x + rect.width), Math.min(x + 1, width), width)
  const bottom = clamp(Math.round(rect.y + rect.height), Math.min(y + 1, height), height)
  return { x, y, width: right - x, height: bottom - y }
}

/** 預覽圖座標 → 原圖像素。scale = 原圖寬 / 預覽顯示寬。 */
export function toSourceRect(rect: CropRect, scale: number, width: number, height: number): CropRect {
  return clampRect({ x: rect.x * scale, y: rect.y * scale, width: rect.width * scale, height: rect.height * scale },
    width, height)
}

/**
 * 依比例修正矩形：保持中心點不變，寬高按 ratio（w / h）調整，再夾回邊界。
 * ratio 為 null 代表自由裁剪。返回的矩形永遠在 (0, 0, width, height) 之內。
 */
export function fitRatio(rect: CropRect, ratio: number | null, width: number, height: number): CropRect {
  const centerX = rect.x + rect.width / 2
  const centerY = rect.y + rect.height / 2
  let w = Math.max(1, rect.width)
  let h = Math.max(1, rect.height)
  if (ratio) {
    if (w / h > ratio) w = h * ratio
    else h = w / ratio
    // 超出邊界時先縮到放得下，比例不變
    const shrink = Math.min(1, width / w, height / h)
    w *= shrink
    h *= shrink
  }
  const x = clamp(centerX - w / 2, 0, Math.max(0, width - w))
  const y = clamp(centerY - h / 2, 0, Math.max(0, height - h))
  return { x, y, width: w, height: h }
}

/** 圖片中央、指定比例的初始框；ratio 為 null 時留 90% 邊距。 */
export function initialRect(width: number, height: number, ratio: number | null): CropRect {
  const w = ratio ? (width / height > ratio ? height * ratio : width) : width * 0.9
  const h = ratio ? w / ratio : height * 0.9
  return { x: (width - w) / 2, y: (height - h) / 2, width: w, height: h }
}

/**
 * 讀入使用者選的圖片：回傳轉正後的原圖尺寸與預覽縮圖。
 * 手機原圖可能上萬像素，預覽一律縮到 previewMaxEdge 以內；真正落盤時只渲染使用者框住的區域。
 */
export async function loadImage(file: Blob, previewMaxEdge = 1280): Promise<LoadedImage> {
  const decoded = await decodeImage(file)
  const preview = fitDimensions(decoded.width, decoded.height, previewMaxEdge)
  return {
    // dialog 收尾會呼叫 bitmap.close()；現代瀏覽器都走 createImageBitmap 分支
    bitmap: decoded.source as ImageBitmap,
    width: decoded.width,
    height: decoded.height,
    preview: drawScaled(decoded.source, decoded.width, decoded.height, preview.width, preview.height),
  }
}

/**
 * 按原圖像素座標裁切，直接輸出壓好的 JPEG（先填白底，PNG 透明區域不會變黑）。
 * rect 超出邊界會自動夾回；輸出保證 ≤ RECEIPT_TARGET_BYTES。
 */
export async function cropImage(image: LoadedImage, rect: CropRect): Promise<CropResult> {
  const area = clampRect(rect, image.width, image.height)
  const canvas = cropCanvas(image.bitmap, area.x, area.y, area.width, area.height, true)
  const encoded = await compressCanvas(canvas, {
    targetBytes: RECEIPT_TARGET_BYTES,
    minQuality: RECEIPT_MIN_QUALITY,
  })
  return { blob: encoded.blob, width: encoded.width, height: encoded.height }
}

/** 裁切結果的檔名：沿用原檔名，副檔名改成 .jpg（輸出是 JPEG）。 */
export function croppedFileName(original: string) {
  const base = original.replace(/\.[^.]+$/, '').trim() || 'receipt'
  return `${base}.jpg`
}

/** 包成 File 給上傳接口；後端按檔頭判斷類型，這裡的 type 只影響表單。 */
export function toJpegFile(result: CropResult, originalName: string) {
  return new File([result.blob], croppedFileName(originalName), { type: 'image/jpeg', lastModified: Date.now() })
}
