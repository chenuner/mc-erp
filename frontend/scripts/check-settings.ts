/**
 * 共用設定 fallback 與文件資產映射的純函數檢查（不依賴 DOM）。
 * 跑法：pnpm -C frontend run check
 *
 * 用 Node 的原生 TypeScript 型別剝離直接 import src/utils/documentSettings.ts，
 * 不改前端建置設定、不引入測試框架（specs/tech-stack.md 沒有的依賴不能用）。
 */
import {
  EFFECTIVE_DEFAULTS,
  GROUPS,
  effectiveText,
  resolveDocumentAssets,
  resolveLabel,
} from '../src/utils/documentSettings.ts'

let checks = 0
function check(condition: boolean, message: string) {
  if (!condition) throw new Error(message)
  checks++
}

const definitions = GROUPS.flatMap((group) => group.items)

check(GROUPS.map((group) => group.code).join(',') === 'company,vo', 'two groups in company/vo order')
check(
  definitions.map((item) => item.key).join(',') ===
    'CompanyNameZh,CompanyNameEn,LogoFileId,SignatureFileId,ChopFileId,VOSignaturePrefix,VOSignatureCompanyName,VOSignatureLabel',
  'exact 8 setting keys',
)

check(Object.keys(EFFECTIVE_DEFAULTS).length === 5, 'fallback map has exactly 5 text defaults')
check(EFFECTIVE_DEFAULTS.CompanyNameZh === '銘成工程有限公司', 'company zh default')
check(EFFECTIVE_DEFAULTS.CompanyNameEn === 'MSUCCE ENGINEERING CO. LIMITED', 'company en default')
check(
  EFFECTIVE_DEFAULTS.VOSignaturePrefix === 'For and on behalf of' &&
    EFFECTIVE_DEFAULTS.VOSignatureCompanyName === 'Msucce Engineering CO., Ltd' &&
    EFFECTIVE_DEFAULTS.VOSignatureLabel === '(Company Chop & Signature)',
  'VO signature defaults',
)

check(effectiveText(null, 'default') === 'default', 'null falls back')
check(effectiveText('  ', 'default') === 'default', 'blank falls back')
check(effectiveText(' x ', 'default') === 'x', 'custom trims')

check(
  resolveLabel('  ', '公司中文名') === '公司中文名' && resolveLabel(' 自訂 ', '公司中文名') === '自訂',
  'label falls back and trims',
)

const assets = resolveDocumentAssets({
  LogoFileId: 'logo-id',
  SignatureFileId: ' signature-id ',
  ChopFileId: null,
})
check(
  assets.logo === 'logo-id' && assets.signature === 'signature-id' && assets.chop === null,
  'document assets map to the right file group',
)

console.log(`PASS: ${checks} settings checks`)
