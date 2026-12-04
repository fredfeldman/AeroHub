import type { WefaxDecoderState } from '../../types.ts'

export function WefaxStatus({ state }: { state: WefaxDecoderState | null }) {
  if (!state) {
    return <p className="empty-state">No WEFAX state yet.</p>
  }

  return (
    <div>
      <dl className="metrics compact">
        <div>
          <dt>IOC</dt>
          <dd>{state.ioc}</dd>
        </div>
        <div>
          <dt>Line rate</dt>
          <dd>{state.lineRateRpm} rpm</dd>
        </div>
        <div>
          <dt>Lines</dt>
          <dd>{state.linesReceived}</dd>
        </div>
        <div>
          <dt>Slant</dt>
          <dd>{state.slantCorrection.toFixed(1)}</dd>
        </div>
      </dl>
      {state.warnings.length > 0 ? (
        <ul className="warnings">
          {state.warnings.map((warning) => (
            <li key={warning.code}>
              <strong>{warning.code}</strong>
              <span>{warning.message}</span>
            </li>
          ))}
        </ul>
      ) : (
        <p className="empty-state">No WEFAX warnings.</p>
      )}
    </div>
  )
}
