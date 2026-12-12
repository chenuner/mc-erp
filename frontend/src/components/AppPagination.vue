<script setup lang="ts">
import { nextTick } from 'vue'

/**
 * 全系統共用分頁。頁碼、每頁條數、總數都由父層持有，
 * 換頁或換每頁條數只發一次 change，避免各頁自己寫一套事件。
 */
const props = withDefaults(defineProps<{
  currentPage: number
  pageSize: number
  total: number
  pageSizes?: number[]
  pagerCount?: number
}>(), {
  pageSizes: () => [20, 50, 100],
  pagerCount: 5,
})

const emit = defineEmits<{
  'update:currentPage': [value: number]
  'update:pageSize': [value: number]
  'current-change': [value: number]
  'size-change': [value: number]
  change: [value: { page: number; pageSize: number }]
}>()

let sizeChanging = false

function onCurrentChange(value: number) {
  if (sizeChanging) return
  emit('update:currentPage', value)
  emit('current-change', value)
  emit('change', { page: value, pageSize: props.pageSize })
}

function onSizeChange(value: number) {
  sizeChanging = true
  emit('update:pageSize', value)
  emit('size-change', value)
  // 不在這裡改 currentPage：各頁自己決定是否回首頁，避免 watch 與事件重複載入。
  emit('change', { page: 1, pageSize: value })
  void nextTick(() => { sizeChanging = false })
}
</script>

<template>
  <div class="app-pagination">
    <el-pagination
      :current-page="currentPage"
      :page-size="pageSize"
      :page-sizes="pageSizes"
      :pager-count="pagerCount"
      :total="total"
      layout="total, prev, pager, next, sizes"
      @current-change="onCurrentChange"
      @size-change="onSizeChange"
    />
  </div>
</template>

<style scoped>
.app-pagination {
  display: flex;
  justify-content: flex-end;
  flex-wrap: wrap;
  padding: 16px 0;
}

.app-pagination :deep(.el-pagination) {
  flex-wrap: wrap;
}

.app-pagination :deep(.el-pagination__sizes .el-select) {
  width: 112px;
}

@media (max-width: 600px) {
  .app-pagination { justify-content: flex-start; }
}
</style>
