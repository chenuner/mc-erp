import type { SettingKind } from '../api/system'

/** 共用設定頁的兩張卡：公司共用、VO 簽名；後端以 groupCode 回傳。 */
export type SettingGroup = 'company' | 'vo'

/** 圖片設定對應的 SystemDocumentAsset 字典識別碼（同時也是檔案分類碼）。 */
export type DocumentAssetKey = 'logo' | 'signature' | 'chop'

export interface SettingDefinition {
  key: string
  label: string
  groupCode: SettingGroup
  kind: SettingKind
  maxLength: number
  /** 只有圖片設定有值；文字為 null。 */
  fileCode: DocumentAssetKey | null
}

export interface SettingGroupInfo {
  code: SettingGroup
  label: string
  items: SettingDefinition[]
}

/**
 * 8 個設定 key 的靜態定義：分組順序、中文 label、型別、長度、圖片分類碼。
 * 與後端 SettingDefinitions 保持一致；DB label 為空時用它補。
 */
export const GROUPS: SettingGroupInfo[] = [
  {
    code: 'company',
    label: '公司共用',
    items: [
      { key: 'CompanyNameZh', label: '公司中文名', groupCode: 'company', kind: 'text', maxLength: 200, fileCode: null },
      { key: 'CompanyNameEn', label: '公司英文名', groupCode: 'company', kind: 'text', maxLength: 200, fileCode: null },
      { key: 'LogoFileId', label: '公司 Logo', groupCode: 'company', kind: 'file', maxLength: 0, fileCode: 'logo' },
      { key: 'SignatureFileId', label: '公司簽名圖', groupCode: 'company', kind: 'file', maxLength: 0, fileCode: 'signature' },
      { key: 'ChopFileId', label: '公司章', groupCode: 'company', kind: 'file', maxLength: 0, fileCode: 'chop' },
    ],
  },
  {
    code: 'vo',
    label: 'VO 簽名',
    items: [
      { key: 'VOSignaturePrefix', label: 'VO 上款', groupCode: 'vo', kind: 'text', maxLength: 200, fileCode: null },
      { key: 'VOSignatureCompanyName', label: 'VO 簽名區英文名', groupCode: 'vo', kind: 'text', maxLength: 200, fileCode: null },
      { key: 'VOSignatureLabel', label: 'VO 底部標籤', groupCode: 'vo', kind: 'text', maxLength: 200, fileCode: null },
    ],
  },
]

/**
 * 文字設定的 fallback（與後端 SettingDefinitions.DefaultValue 一致）。
 * 圖片沒有預設：缺圖就留白，Logo 由列印頁自己退回 /msucce-logo.png。
 */
export const EFFECTIVE_DEFAULTS: Record<string, string> = {
  CompanyNameZh: '銘成工程有限公司',
  CompanyNameEn: 'MSUCCE ENGINEERING CO. LIMITED',
  VOSignaturePrefix: 'For and on behalf of',
  VOSignatureCompanyName: 'Msucce Engineering CO., Ltd',
  VOSignatureLabel: '(Company Chop & Signature)',
}

/** 空字串／純空白等於沒設定；有值就 trim 後使用，否則回 fallback。 */
export function effectiveText(value: string | null | undefined, fallback: string): string {
  return value?.trim() || fallback
}

/** DB label 非空就用它（trim），否則退回靜態定義的 label。 */
export function resolveLabel(label: string | null | undefined, fallback: string): string {
  return effectiveText(label, fallback)
}

export interface DocumentAssets {
  logo: string | null
  signature: string | null
  chop: string | null
}

/**
 * 從 settings 值取出三個圖片 id；空白視同未設定。
 * 純函數、不發 API；要顯示圖片時由呼叫端用 getFileBlob 取。
 */
export function resolveDocumentAssets(
  values: Record<string, string | null | undefined>,
): DocumentAssets {
  const assets: DocumentAssets = { logo: null, signature: null, chop: null }
  for (const group of GROUPS) {
    for (const definition of group.items) {
      if (definition.fileCode) {
        assets[definition.fileCode] = effectiveText(values[definition.key], '') || null
      }
    }
  }
  return assets
}

/**
 * 上傳圖片到指定的 SystemDocumentAsset 字典項，回傳檔案 id。
 * 動態 import storage API：讓純函數檢查可以直接跑 Node，不用載入 axios/Element Plus。
 */
export async function uploadDocumentAsset(typeId: string, file: File): Promise<string> {
  const { uploadFile } = await import('../api/storage')
  return (await uploadFile(typeId, file)).id
}
