<script setup lang="ts">
import { computed, onMounted, reactive, ref } from 'vue'
import { ElMessage } from 'element-plus'
import SettingAssetUpload from '@/components/system/SettingAssetUpload.vue'
import { getEffectiveSystemSettings, updateSystemSettings, type SystemSettingItem } from '@/api/system'
import { GROUPS, resolveLabel } from '@/utils/documentSettings'

/**
 * 共用設定：載入 effective 設定（文字已補內建預設）按 API groupCode 分兩張卡，
 * 讓管理員看到列印時真正會用的值；清空後列印仍會回內建預設。
 * 儲存只送目前頁面的值；成功後一定重新載入 effective，不以本地值假裝成功。
 */
interface SettingField {
  item: SystemSettingItem
  label: string
}

interface SettingSection {
  code: string
  label: string
  fields: SettingField[]
}

const definitionByKey = new Map(GROUPS.flatMap((group) => group.items).map((item) => [item.key, item]))
const groupLabelByCode = new Map<string, string>(GROUPS.map((group) => [group.code, group.label]))

const loading = ref(false)
const saving = ref(false)
const items = ref<SystemSettingItem[]>([])
const values = reactive<Record<string, string | null>>({})
/** 每個圖片欄位各自回報上傳中；任一未落地就不准保存，否則 PUT 會漏掉新 id。 */
const assetBusy = reactive<Record<string, boolean>>({})
const anyAssetBusy = computed(() => Object.values(assetBusy).some(Boolean))

const sections = computed<SettingSection[]>(() => {
  // 分組以 API groupCode 為準；順序沿用 GROUPS（company → vo），未知分組接在後面。
  const byCode = new Map<string, SystemSettingItem[]>()
  for (const item of items.value) {
    const list = byCode.get(item.groupCode)
    if (list) list.push(item)
    else byCode.set(item.groupCode, [item])
  }
  const codes = [...new Set([...GROUPS.map((group) => group.code), ...byCode.keys()])]
  return codes
    .filter((code) => byCode.has(code))
    .map((code) => ({
      code,
      label: groupLabelByCode.get(code) ?? code,
      fields: (byCode.get(code) ?? []).map((item) => ({
        item,
        // label 以 API 為準；DB label 為空才退回靜態定義。
        label: resolveLabel(item.label, definitionByKey.get(item.key)?.label ?? item.key),
      })),
    }))
})

function applyRows(rows: SystemSettingItem[]) {
  items.value = rows
  for (const key of Object.keys(values)) delete values[key]
  for (const row of rows) {
    values[row.key] = row.kind === 'file' ? (row.value || null) : (row.value ?? '')
  }
}

async function load(): Promise<boolean> {
  loading.value = true
  try {
    applyRows(await getEffectiveSystemSettings())
    return true
  } catch {
    /* 攔截器已提示 */
    return false
  } finally {
    loading.value = false
  }
}

async function save() {
  // 原生 Enter 也走這裡：保存中或圖片仍在上傳就直接忽略，避免送出不含新 id 的值。
  if (saving.value || anyAssetBusy.value) return
  saving.value = true
  try {
    await updateSystemSettings({ ...values })
    // 成功後一定重載 raw 再提示；重載失敗時由攔截器報錯，不顯示成功。
    if (await load()) ElMessage.success('共用設定已保存')
  } catch {
    /* 攔截器已顯示 API 訊息；保留頁面現值，不假裝成功 */
  } finally {
    saving.value = false
  }
}

onMounted(load)
</script>

<template>
  <div class="settings-view">
    <div class="page-header">
      <div>
        <h1 class="page-title">共用設定</h1>
        <p class="page-desc">
          公司共用資料與 VO 簽名區的單值／圖片設定；文字已預填內建預設，列印時用這裡的值。圖片未上傳時 Logo 用內建圖，簽名／章留白。
        </p>
      </div>
      <div class="page-actions">
        <el-button
          type="primary"
          :loading="saving"
          :disabled="loading || sections.length === 0 || anyAssetBusy"
          @click="save"
        >
          保存
        </el-button>
      </div>
    </div>

    <div v-loading="loading" class="settings-body">
      <el-empty v-if="!loading && sections.length === 0" description="沒有可設定的項目" />
      <el-form v-else label-position="top" class="settings-form" @submit.prevent="save">
        <div class="settings-grid">
          <el-card
            v-for="section in sections"
            :key="section.code"
            shadow="never"
            class="settings-card"
          >
            <template #header>
              <span class="card-title">{{ section.label }}</span>
            </template>
            <div class="field-grid">
              <template v-for="field in section.fields" :key="field.item.key">
                <el-form-item v-if="field.item.kind === 'text'" :label="field.label" class="field-wide">
                  <el-input
                    v-model="values[field.item.key]"
                    :maxlength="field.item.maxLength"
                    show-word-limit
                  />
                </el-form-item>
                <SettingAssetUpload
                  v-else
                  v-model="values[field.item.key]"
                  v-model:busy="assetBusy[field.item.key]"
                  :file-type-id="field.item.fileTypeId"
                  :label="field.label"
                  :disabled="saving"
                />
              </template>
            </div>
          </el-card>
        </div>
      </el-form>
    </div>
  </div>
</template>

<style scoped>
.settings-view {
  display: flex;
  flex-direction: column;
  gap: 16px;
}

.page-header {
  display: flex;
  align-items: flex-start;
  justify-content: space-between;
  gap: 16px;
}

.page-title {
  margin: 0 0 4px;
  font-size: 24px;
  font-weight: 600;
}

.page-desc {
  margin: 0;
  max-width: 760px;
  color: var(--mc-text-secondary);
}

.page-actions {
  flex: none;
  padding-top: 4px;
}

.settings-body {
  min-height: 120px;
}

.settings-grid {
  display: grid;
  grid-template-columns: minmax(0, 1.6fr) minmax(0, 1fr);
  gap: 16px;
  align-items: start;
}

.settings-card {
  border: 1px solid var(--mc-border);
}

.card-title {
  font-size: 18px;
  font-weight: 500;
}

.field-grid {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(190px, 1fr));
  gap: 0 16px;
}

.field-wide {
  grid-column: 1 / -1;
}

@media (max-width: 1100px) {
  .settings-grid {
    grid-template-columns: minmax(0, 1fr);
  }
}
</style>
