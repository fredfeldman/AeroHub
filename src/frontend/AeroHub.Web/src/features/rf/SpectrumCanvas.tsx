import { useEffect, useRef } from 'react'
import type { SpectrumFrame } from '../../types.ts'
import { subscribeAnimated, type RfStream } from './rfStream.ts'

export function SpectrumCanvas({ stream }: { stream: RfStream }) {
  const canvasRef = useRef<HTMLCanvasElement | null>(null)

  useEffect(() => {
    const canvas = canvasRef.current

    if (!canvas) {
      return
    }

    return subscribeAnimated(stream, () => drawSpectrum(canvas, stream.getFrame()))
  }, [stream])

  return <canvas className="spectrum-canvas" ref={canvasRef} width="760" height="220" aria-label="Synthetic spectrum display" />
}

function drawSpectrum(canvas: HTMLCanvasElement, frame: SpectrumFrame | null) {
  const context = canvas.getContext('2d')

  if (!context) {
    return
  }

  context.clearRect(0, 0, canvas.width, canvas.height)
  context.fillStyle = '#0b1216'
  context.fillRect(0, 0, canvas.width, canvas.height)
  context.strokeStyle = '#24343c'
  context.lineWidth = 1

  for (let y = 40; y < canvas.height; y += 40) {
    context.beginPath()
    context.moveTo(0, y)
    context.lineTo(canvas.width, y)
    context.stroke()
  }

  if (!frame) {
    context.fillStyle = '#8fa2aa'
    context.fillText('Waiting for synthetic spectrum replay', 18, 34)
    return
  }

  context.strokeStyle = '#9be7c0'
  context.lineWidth = 2
  context.beginPath()

  frame.bins.forEach((bin, index) => {
    const x = (index / Math.max(frame.bins.length - 1, 1)) * canvas.width
    const normalized = Math.max(0, Math.min(1, (bin + 110) / 85))
    const y = canvas.height - normalized * (canvas.height - 20) - 10

    if (index === 0) {
      context.moveTo(x, y)
    } else {
      context.lineTo(x, y)
    }
  })

  context.stroke()
  context.fillStyle = '#8fa2aa'
  context.fillText(`${frame.centerFrequencyMHz.toFixed(3)} MHz / ${frame.spanKHz.toFixed(0)} kHz / #${frame.sequence}`, 18, 24)
}
