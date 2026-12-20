import { useState } from 'react'
import type { ExternalDecoderProcess } from '../../types.ts'

export type DecoderLaunch = { executablePath: string; arguments: string }

/** Example arguments per decoder, shown as placeholders: the device, then frequencies. */
const EXAMPLE_ARGUMENTS: Record<string, string> = {
  acarsdec: '--rtlsdr 0 -g 40 136.650 136.800 136.975',
  dumphfdl: '--soapysdr driver=airspyhf --sample-rate 912000 8927 8948 8960 8977',
  dumpvdl2: '--rtlsdr 0 --gain 40 136725000 136975000',
}

/**
 * Executable and arguments for a decoder AeroHub launches. The fields start from the
 * decoder's saved values; AeroHub adds its own JSON output option when it launches.
 */
export function DecoderLaunchForm({
  process,
  onStart,
  onStop,
}: {
  process: ExternalDecoderProcess
  onStart: (processId: string, launch: DecoderLaunch) => void
  onStop: (processId: string) => void
}) {
  const [executablePath, setExecutablePath] = useState(process.executablePath ?? process.id)
  const [argumentsText, setArgumentsText] = useState(process.arguments ?? '')
  // Degraded without a pid is the wait before an automatic restart: the decoder is still
  // supervised, so it needs Stop (Start would be refused as "already running").
  const isRunning = process.processId !== undefined || process.state === 'Starting' || process.state === 'Degraded'

  return (
    <form
      className="decoder-launch"
      onSubmit={(event) => {
        event.preventDefault()
        onStart(process.id, { executablePath, arguments: argumentsText })
      }}
    >
      <label>
        <span>Executable</span>
        <input value={executablePath} onChange={(event) => setExecutablePath(event.target.value)} disabled={isRunning} spellCheck={false} />
      </label>
      <label>
        <span>Arguments</span>
        <input
          value={argumentsText}
          onChange={(event) => setArgumentsText(event.target.value)}
          disabled={isRunning}
          placeholder={EXAMPLE_ARGUMENTS[process.id]}
          spellCheck={false}
        />
      </label>
      {isRunning ? (
        <button className="action" type="button" onClick={() => onStop(process.id)}>
          Stop {process.id}
        </button>
      ) : (
        <button className="action" type="submit">
          Start {process.id}
        </button>
      )}
      <small>
        {process.processId !== undefined ? `pid ${process.processId} · ` : ''}
        {process.linesRead ?? 0} lines / {process.messagesPublished ?? 0} messages / {process.framesWithoutMessages ?? 0} other frames
      </small>
    </form>
  )
}
