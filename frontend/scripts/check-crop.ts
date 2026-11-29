/**
 * 票據裁剪 + 圖片壓縮的純函數檢查（不依賴 DOM / Canvas）。
 * 跑法：pnpm -C frontend run check
 *
 * 用 Node 24 的原生 TypeScript 型別剝離直接 import src/utils/*.ts，
 * 不改前端建置設定、不引入測試框架（specs/tech-stack.md 沒有的依賴不能用）。
 */
import assert from 'node:assert/strict'
import { clampRect, croppedFileName, fitRatio, initialRect, toSourceRect, MAX_UPLOAD_BYTES } from '../src/utils/cropImage.ts'
import { detectInkRect } from '../src/utils/receiptDetect.ts'
import {
  CARD_TARGET_BYTES,
  fitDimensions,
  isCompressibleJpeg,
  RECEIPT_TARGET_BYTES,
  STORAGE_MAX_EDGE,
  STORAGE_TARGET_BYTES,
  SUPER_RECEIPT_MAX_EDGE,
  SUPER_RECEIPT_MIN_QUALITY,
  SUPER_RECEIPT_TARGET_BYTES,
} from '../src/utils/imageCompress.ts'

let checks = 0
const check = (condition: boolean, message: string) => {
  assert.ok(condition, message)
  checks++
}

// clampRect：框超出圖片邊界時夾回，尺寸至少 1px 且不為負
check(JSON.stringify(clampRect({ x: -20, y: -5, width: 50, height: 40 }, 100, 80)) === '{"x":0,"y":0,"width":30,"height":35}',
  'clampRect trims overflow on the top-left')
check(JSON.stringify(clampRect({ x: 90, y: 70, width: 50, height: 40 }, 100, 80)) === '{"x":90,"y":70,"width":10,"height":10}',
  'clampRect trims overflow on the bottom-right')
check(JSON.stringify(clampRect({ x: 500, y: 500, width: 10, height: 10 }, 100, 80)) === '{"x":99,"y":79,"width":1,"height":1}',
  'clampRect keeps at least one pixel inside the image')
const tiny = clampRect({ x: 10.4, y: 10.6, width: 0.2, height: 0.2 }, 100, 100)
check(tiny.width >= 1 && tiny.height >= 1, 'clampRect never produces a zero-size crop')

// toSourceRect：預覽世界 → 原圖像素；scale = 原圖寬 / 預覽顯示寬
check(JSON.stringify(toSourceRect({ x: 10, y: 20, width: 100, height: 50 }, 4, 4000, 3000))
  === '{"x":40,"y":80,"width":400,"height":200}', 'toSourceRect scales preview coordinates to source pixels')
check(toSourceRect({ x: 0, y: 0, width: 2000, height: 2000 }, 4, 4000, 3000).height === 3000,
  'toSourceRect never exceeds the source height')

// fitRatio：鎖比例後保持中心、不超出邊界
const locked = fitRatio({ x: 10, y: 10, width: 200, height: 100 }, 1, 300, 200)
check(Math.abs(locked.width - locked.height) < 0.001, 'fitRatio makes the rect square')
check(Math.abs((locked.x + locked.width / 2) - 110) < 0.001 && Math.abs((locked.y + locked.height / 2) - 60) < 0.001,
  'fitRatio keeps the centre')
const oversized = fitRatio({ x: 0, y: 0, width: 300, height: 300 }, 16 / 9, 300, 200)
check(oversized.x >= 0 && oversized.y >= 0 && oversized.x + oversized.width <= 300.001 && oversized.y + oversized.height <= 200.001,
  'fitRatio shrinks to fit the image instead of leaving the bounds')
check(Math.abs(oversized.width / oversized.height - 16 / 9) < 0.001, 'fitRatio keeps the aspect ratio when shrinking')
const free = fitRatio({ x: 0, y: 0, width: 120, height: 80 }, null, 300, 200)
check(free.width === 120 && free.height === 80, 'fitRatio leaves free cropping untouched')

// initialRect：預設框置中
const centered = initialRect(400, 200, 1)
check(centered.width === 200 && centered.height === 200 && centered.x === 100 && centered.y === 0,
  'initialRect centres the default square')
const freeStart = initialRect(400, 200, null)
check(Math.abs(freeStart.width - 360) < 0.001 && Math.abs(freeStart.x - 20) < 0.001, 'initialRect leaves a 5% margin when free')

// 檔名與上限常數
check(croppedFileName('IMG_0001.HEIC.jpg') === 'IMG_0001.HEIC.jpg', 'croppedFileName keeps a single extension')
check(croppedFileName('scan.png') === 'scan.jpg', 'croppedFileName switches to .jpg')
check(croppedFileName('  ') === 'receipt.jpg', 'croppedFileName falls back to receipt.jpg')
check(MAX_UPLOAD_BYTES === 4 * 1024 * 1024, 'MAX_UPLOAD_BYTES matches the backend limit')

// fitDimensions：等比縮到長邊上限，不放大、不縮到 0
check(JSON.stringify(fitDimensions(4000, 3000, 2560)) === '{"width":2560,"height":1920}', 'fitDimensions fits the long edge')
check(JSON.stringify(fitDimensions(3000, 4000, 2560)) === '{"width":1920,"height":2560}', 'fitDimensions handles portrait photos')
check(fitDimensions(1000, 800, 2560).width === 1000, 'fitDimensions never upscales')
check(JSON.stringify(fitDimensions(4000, 3000)) === '{"width":4000,"height":3000}', 'fitDimensions keeps the size without maxEdge')
const thin = fitDimensions(1, 10000, 2560)
check(thin.width === 1 && thin.height === 2560, 'fitDimensions never goes below one pixel')

// 壓縮參數：每一檔都留了餘量，最嚴的 4 MB 上限在後端
check(RECEIPT_TARGET_BYTES < MAX_UPLOAD_BYTES && CARD_TARGET_BYTES < MAX_UPLOAD_BYTES,
  'compression targets stay under the backend upload limit')
check(STORAGE_TARGET_BYTES < CARD_TARGET_BYTES && STORAGE_MAX_EDGE > 1920,
  'library photos are compressed hardest, attendance cards keep their pixels')
check(isCompressibleJpeg('image/jpeg') && isCompressibleJpeg('image/jpg') && !isCompressibleJpeg('image/png'),
  'only JPEG photos get re-encoded in the library')

// 超級壓縮：歸檔圖比上傳目標更小，但仍在人眼可讀的範圍
check(SUPER_RECEIPT_TARGET_BYTES < RECEIPT_TARGET_BYTES && SUPER_RECEIPT_TARGET_BYTES < SUPER_RECEIPT_MAX_EDGE * 200,
  'super compression is smaller than the upload target')
check(SUPER_RECEIPT_MIN_QUALITY <= 0.6 && SUPER_RECEIPT_MAX_EDGE >= 2000,
  'super compression keeps enough pixels for a readable archive copy')

// 自動框選：合成「木桌 + 白紙 + 深色表格線」，框要落在紙內、蓋住整塊內容
function paperPhoto(width: number, height: number) {
  const data = new Uint8ClampedArray(width * height * 4)
  for (let y = 0; y < height; y++) {
    for (let x = 0; x < width; x++) {
      const onPaper = x >= 20 && x < 100 && y >= 25 && y < 140
      let level = onPaper ? 238 : 150 + ((x * 37 + y * 13) % 17)
      if (onPaper && y >= 40 && y < 130 && (y - 40) % 9 === 0 && x >= 30 && x < 90) level = 40
      const offset = (y * width + x) * 4
      data[offset] = level
      data[offset + 1] = level
      data[offset + 2] = level
      data[offset + 3] = 255
    }
  }
  return { data, width, height }
}

const ink = detectInkRect(paperPhoto(120, 160))
check(ink !== null, 'detectInkRect finds the printed block on a paper photo')
if (ink) {
  check(ink.x >= 20 && ink.y >= 25 && ink.x + ink.width <= 100 && ink.y + ink.height <= 145,
    'detectInkRect stays inside the paper instead of the whole photo')
  check(ink.width >= 45 && ink.height >= 70, 'detectInkRect keeps the whole printed block')
}
check(detectInkRect({ data: new Uint8ClampedArray(80 * 80 * 4).fill(255), width: 80, height: 80 }) === null,
  'detectInkRect leaves a blank page alone')
const dark = new Uint8ClampedArray(80 * 80 * 4).fill(60)
check(detectInkRect({ data: dark, width: 80, height: 80 }) === null,
  'detectInkRect leaves a photo without paper alone')

console.log(`PASS: ${checks} crop checks (no DOM)`)
