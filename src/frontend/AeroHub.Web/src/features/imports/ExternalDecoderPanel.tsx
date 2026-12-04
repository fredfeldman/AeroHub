import type { ExternalDecoderDiagnostic, ExternalDecoderProcess } from '../../types.ts'
import { DecoderLaunchForm, type DecoderLaunch } from './DecoderLaunchForm.tsx'
import { ExternalDiagnostics } from './ExternalDiagnostics.tsx'
import './imports.css'

export function ExternalDecoderPanel({
  processes,
  diagnostics,
  stateText,
  onSimulate,
  onStart,
  onStop,
}: {
  processes: ExternalDecoderProcess[]
  diagnostics: ExternalDecoderDiagnostic[]
  stateText: string
  onSimulate: (processId: string, scenario: string) => void
  onStart: (processId: string, launch: DecoderLaunch) => void
  onStop: (processId: string) => void
}) {
  return (
    <section className="external-panel" aria-label="External decoder process state">
      <div className="panel-heading compact-heading">
        <h2>External Processes</h2>
        <span>{diagnostics.length} events</span>
      </div>
      <p className="panel-copy status-line">{stateText}</p>
      <div className="process-list">
        {processes.map((process) => (
          <article key={process.id}>
            <div>
              <strong>{process.name}</strong>
              <span>{process.detectedVersion ?? process.executableName} / {process.state}</span>
              <span>restarts {process.restartCount}/{process.restartLimit}</span>
              {process.lastError ? <small>{process.lastError}</small> : null}
            </div>
            {process.canLaunch ? <DecoderLaunchForm process={process} onStart={onStart} onStop={onStop} /> : null}
            <div className="scenario-actions" aria-label={`Simulated scenarios for ${process.name}`}>
              {['start', 'crash', 'timeout', 'malformed-output', 'restart-limit'].map((scenario) => (
                <button
                  key={scenario}
                  type="button"
                  disabled={process.processId !== undefined}
                  onClick={() => onSimulate(process.id, scenario)}
                  aria-label={`Simulate ${scenario} for ${process.name}`}
                >
                  {scenario}
                </button>
              ))}
            </div>
          </article>
        ))}
      </div>
      <ExternalDiagnostics diagnostics={diagnostics} />
    </section>
  )
}
