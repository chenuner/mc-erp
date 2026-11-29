/**
 * 票據自動框選（純函數，不碰 DOM，Node 也能跑）。
 *
 * 思路：票據 = 白紙上的深色筆畫。
 * 1. 用亮度直方圖的 p95 估「紙面亮度」；
 * 2. 標記「本身比紙面暗、周圍 2px 內有一塊更亮的紙面」的像素 —— 文字筆畫。
 *    木桌面也暗，但四周一樣暗、沒有紙面襯底，不會被算進來；純白紙沒有筆畫也不算；
 * 3. 取所有筆畫的外接矩形，四周留 2% 當紙邊，夾回圖片內。
 *
 * 找不到（純白紙、全暗照片）或結果不可信就回 null，呼叫端保留原本的框。
 */

export interface PixelSource {
  /** RGBA 像素，length = width * height * 4。 */
  data: Uint8ClampedArray | ArrayLike<number>
  width: number
  height: number
}

export interface InkRect {
  x: number
  y: number
  width: number
  height: number
}

/** 低於紙面亮度這個比例才算筆畫；桌面、陰影都比這個亮，只有印刷字夠暗。 */
const INK_RATIO = 0.62
/** 鄰居高於紙面亮度這個比例才算「紙」。 */
const PAPER_RATIO = 0.78
/** 筆畫與紙面的最小亮度差，擋掉木紋、桌面陰影那種「暗但沒有紙襯底」的地方。 */
const CONTRAST_STEP = 35
/** 鄰居取樣半徑（像素）；字太細容易被當成孤立的暗點。 */
const RADIUS = 2
/** 外接矩形四周保留的紙邊比例。 */
const PAD_RATIO = 0.02
/** 筆畫像素少於總像素這個比例，視為沒找到。 */
const MIN_PIXELS = 0.004
/** 離照片邊緣這麼近的地方不看：那裡常常是桌布、陰影或照片本身的暗角。 */
const EDGE_MARGIN = 4

/**
 * 找出票據（白紙 + 深色字）的範圍。
 * 回傳的座標與傳入像素同一個尺度；找不到就回 null。
 */
export function detectInkRect(image: PixelSource): InkRect | null {
  const { data, width, height } = image
  if (width < 8 || height < 8 || data.length < width * height * 4) return null
  const total = width * height

  // 1. 亮度 + 直方圖，取 p95 當紙面亮度
  const gray = new Uint8Array(total)
  const histogram = new Uint32Array(256)
  for (let index = 0; index < total; index++) {
    const offset = index * 4
    const value = (data[offset] * 299 + data[offset + 1] * 587 + data[offset + 2] * 114) / 1000
    const level = Math.min(255, Math.max(0, Math.round(value)))
    gray[index] = level
    histogram[level]++
  }
  let paper = 255
  let seen = 0
  for (let level = 0; level < 256; level++) {
    seen += histogram[level]
    if (seen >= total * 0.95) {
      paper = level
      break
    }
  }
  // 整張都很暗，沒有紙面可找
  if (paper < 32) return null
  const inkMax = paper * INK_RATIO
  const paperMin = paper * PAPER_RATIO

  // 2. 深色像素 + 周圍有紙面 = 文字筆畫；順便記外接矩形
  const margin = Math.max(EDGE_MARGIN, Math.round(Math.min(width, height) * 0.01))
  let count = 0
  let minX = width
  let minY = height
  let maxX = -1
  let maxY = -1
  for (let y = margin; y < height - margin; y++) {
    for (let x = margin; x < width - margin; x++) {
      if (gray[y * width + x] > inkMax) continue
      const level = gray[y * width + x]
      let bright = 0
      for (let dy = -RADIUS; dy <= RADIUS; dy += RADIUS) {
        for (let dx = -RADIUS; dx <= RADIUS; dx += RADIUS) {
          if (dx === 0 && dy === 0) continue
          const neighbour = gray[(y + dy) * width + x + dx]
          if (neighbour >= paperMin && neighbour - level >= CONTRAST_STEP) bright++
        }
      }
      if (bright < 3) continue
      count++
      if (x < minX) minX = x
      if (x > maxX) maxX = x
      if (y < minY) minY = y
      if (y > maxY) maxY = y
    }
  }
  if (count < total * MIN_PIXELS || maxX < minX || maxY < minY) return null

  // 3. 外接矩形四周留一點紙邊，再夾回圖片
  const padX = Math.max(2, Math.round(width * PAD_RATIO))
  const padY = Math.max(2, Math.round(height * PAD_RATIO))
  const x = Math.max(0, minX - padX)
  const y = Math.max(0, minY - padY)
  const right = Math.min(width, maxX + padX)
  const bottom = Math.min(height, maxY + padY)
  return { x, y, width: right - x, height: bottom - y }
}
