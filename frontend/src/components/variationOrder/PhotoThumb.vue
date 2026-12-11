<script setup lang="ts">
import { onBeforeUnmount, ref, watch } from 'vue'
import { getFileBlob } from '@/api/storage'

const props = withDefaults(defineProps<{
  fileId: string | null
  alt?: string
  large?: boolean
}>(), { alt: '照片', large: false })

const url = ref('')
const failed = ref(false)
let seq = 0
let disposed = false
function revoke() {
  if (url.value) URL.revokeObjectURL(url.value)
  url.value = ''
}
watch(() => props.fileId, async (id) => {
  const mine = ++seq
  revoke()
  failed.value = false
  if (!id) return
  try {
    const blob = await getFileBlob(id)
    if (disposed || mine !== seq) return
    url.value = URL.createObjectURL(blob)
  } catch {
    if (disposed || mine !== seq) return
    failed.value = true
  }
}, { immediate: true })
onBeforeUnmount(() => {
  disposed = true
  seq++
  revoke()
})
</script>

<template>
  <div class="photo-thumb" :class="{ large }">
    <img v-if="url" :src="url" :alt="alt" />
    <span v-else-if="failed">圖片載入失敗</span>
    <span v-else>無圖片</span>
  </div>
</template>

<style scoped>
.photo-thumb { width: 64px; height: 48px; display: flex; align-items: center; justify-content: center;
  overflow: hidden; border-radius: 4px; background: #f2f4f7; color: #98a2b3; font-size: 12px; }
.photo-thumb.large { width: 280px; height: 210px; }
.photo-thumb img { width: 100%; height: 100%; object-fit: cover; }
</style>
