import { useEffect, useRef } from 'react'
import type { WefaxImageLine } from '../../types.ts'

export function WefaxCanvas({ lines }: { lines: WefaxImageLine[] }) {
  const canvasRef = useRef<HTMLCanvasElement | null>(null)

  useEffect(() => {
    const canvas = canvasRef.current
    const context = canvas?.getContext('2d')

    if (!canvas || !context) {
      return
    }

    context.clearRect(0, 0, canvas.width, canvas.height)
    context.fillStyle = '#0b1216'
    context.fillRect(0, 0, canvas.width, canvas.height)

    if (lines.length === 0) {
      context.fillStyle = '#8fa2aa'
      context.fillText('Waiting for synthetic WEFAX lines', 18, 28)
      return
    }

    const visibleLines = lines.slice(-140)
    const rowHeight = canvas.height / 140
    const imageData = context.createImageData(canvas.width, Math.max(1, Math.ceil(rowHeight)))

    visibleLines.forEach((line, rowIndex) => {
      const y = Math.floor(canvas.height - (visibleLines.length - rowIndex) * rowHeight)

      for (let x = 0; x < canvas.width; x++) {
        const sourceIndex = Math.floor((x / canvas.width) * line.pixels.length)
        const value = line.pixels[sourceIndex] ?? 0
        const offset = x * 4
        imageData.data[offset] = value
        imageData.data[offset + 1] = value
        imageData.data[offset + 2] = value
        imageData.data[offset + 3] = 255
      }

      context.putImageData(imageData, 0, y)
    })
  }, [lines])

  return <canvas className="wefax-canvas" ref={canvasRef} width="760" height="360" aria-label="WEFAX image display" />
}
