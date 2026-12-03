import { formatTime } from '../../lib/format.ts'
import type { FeederDiagnostic } from '../../types.ts'

export function FeederDiagnostics({ diagnostics }: { diagnostics: FeederDiagnostic[] }) {
  if (diagnostics.length === 0) {
    return <p className="empty-state">No feeder diagnostics yet.</p>
  }

  return (
    <ol className="diagnostics" aria-label="Data feeder diagnostics">
      {diagnostics.slice(0, 4).map((diagnostic) => (
        <li key={diagnostic.id}>
          <strong>{diagnostic.code}</strong>
          <span>{diagnostic.message}</span>
          <small>{diagnostic.feederId} / {diagnostic.severity} / {formatTime(diagnostic.occurredAtUtc)}</small>
        </li>
      ))}
    </ol>
  )
}
