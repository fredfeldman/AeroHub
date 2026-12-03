import { useEffect, useRef } from 'react'
import type { WaterfallRow } from '../../types.ts'
import { subscribeAnimated, type RfStream } from './rfStream.ts'

export function WaterfallCanvas({ stream }: { stream: RfStream }) {
  const canvasRef = useRef<HTMLCanvasElement | null>(null)

  useEffect(() => {
    const canvas = canvasRef.current

    if (!canvas) {
      return
    }

    return subscribeAnimated(stream, () => drawWaterfall(canvas, stream.getRows()))
  }, [stream])

  return <canvas className="waterfall-canvas" ref={canvasRef} width="760" height="220" aria-label="Synthetic waterfall display" />
}

function drawWaterfall(canvas: HTMLCanvasElement, rows: readonly WaterfallRow[]) {
  const context = canvas.getContext('2d')

  if (!context) {
    return
  }

  context.clearRect(0, 0, canvas.width, canvas.height)
  context.fillStyle = '#0b1216'
  context.fillRect(0, 0, canvas.width, canvas.height)

  if (rows.length === 0) {
    context.fillStyle = '#8fa2aa'
    context.fillText('Waiting for synthetic waterfall rows', 18, 28)
    return
  }

  const rowHeight = canvas.height / 80
  const visibleRows = rows.slice(-80)

  visibleRows.forEach((row, rowIndex) => {
    const y = canvas.height - (visibleRows.length - rowIndex) * rowHeight
    const binWidth = canvas.width / Math.max(row.intensities.length, 1)

    row.intensities.forEach((intensity, index) => {
      const green = Math.min(255, 38 + intensity)
      const blue = Math.min(255, 62 + intensity / 2)
      context.fillStyle = `rgb(12, ${green}, ${blue})`
      context.fillRect(index * binWidth, y, Math.ceil(binWidth), Math.ceil(rowHeight))
    })
  })
}
