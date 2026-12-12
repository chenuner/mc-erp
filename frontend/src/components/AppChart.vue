<script setup lang="ts">
/**
 * ECharts 包裝：只負責 init / setOption / resize / dispose。
 * 圖表配置全部由調用方傳 `option`，本組件不認識任何業務數據。
 */
import * as echarts from 'echarts'
import type { EChartsOption } from 'echarts'
import { onBeforeUnmount, onMounted, useTemplateRef, watch } from 'vue'

const props = withDefaults(defineProps<{ option: EChartsOption; height?: string }>(), {
  height: '280px',
})

defineOptions({ name: 'AppChart' })

const el = useTemplateRef<HTMLDivElement>('el')
let chart: echarts.ECharts | null = null
let observer: ResizeObserver | null = null

onMounted(() => {
  if (!el.value) return
  chart = echarts.init(el.value, undefined, { renderer: 'canvas' })
  chart.setOption(props.option, true)
  observer = new ResizeObserver(() => chart?.resize())
  observer.observe(el.value)
})

watch(
  () => props.option,
  (option) => chart?.setOption(option, true),
  { deep: true },
)

onBeforeUnmount(() => {
  observer?.disconnect()
  observer = null
  chart?.dispose()
  chart = null
})
</script>

<template>
  <div ref="el" class="app-chart" :style="{ height: props.height }" />
</template>

<style scoped>
.app-chart {
  width: 100%;
}
</style>
