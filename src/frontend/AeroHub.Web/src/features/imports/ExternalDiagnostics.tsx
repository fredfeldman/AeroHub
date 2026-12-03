import { formatTime } from '../../lib/format.ts'
import type { ExternalDecoderDiagnostic } from '../../types.ts'

export function ExternalDiagnostics({ diagnostics }: { diagnostics: ExternalDecoderDiagnostic[] }) {
  if (diagnostics.length === 0) {
    return <p className="empty-state">No external decoder diagnostics yet.</p>
  }

  return (
    <ol className="diagnostics" aria-label="External decoder diagnostics">
      {diagnostics.map((diagnostic) => (
        <li key={diagnostic.id}>
          <strong>{diagnostic.code}</strong>
          <span>{diagnostic.message}</span>
          <small>{diagnostic.processId} / {diagnostic.severity} / {formatTime(diagnostic.occurredAtUtc)}</small>
        </li>
      ))}
    </ol>
  )
}
