import { formatTime } from '../../lib/format.ts'
import type { HardwareSourceDiagnostic } from '../../types.ts'

export function HardwareDiagnostics({ diagnostics }: { diagnostics: HardwareSourceDiagnostic[] }) {
  if (diagnostics.length === 0) {
    return <p className="empty-state">No hardware source diagnostics yet.</p>
  }

  return (
    <ol className="diagnostics" aria-label="Hardware source diagnostics">
      {diagnostics.slice(0, 4).map((diagnostic) => (
        <li key={diagnostic.id}>
          <strong>{diagnostic.code}</strong>
          <span>{diagnostic.message}</span>
          <small>{diagnostic.sourceId} / {diagnostic.severity} / {formatTime(diagnostic.occurredAtUtc)}</small>
        </li>
      ))}
    </ol>
  )
}
