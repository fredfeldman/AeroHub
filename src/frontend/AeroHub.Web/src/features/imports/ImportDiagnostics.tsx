import { formatTime } from '../../lib/format.ts'
import type { ImportDiagnostic } from '../../types.ts'

export function ImportDiagnostics({ diagnostics }: { diagnostics: ImportDiagnostic[] }) {
  if (diagnostics.length === 0) {
    return <p className="empty-state">No import diagnostics yet.</p>
  }

  return (
    <ol className="diagnostics" aria-label="Import diagnostics">
      {diagnostics.map((diagnostic) => (
        <li key={diagnostic.id}>
          <strong>{diagnostic.code}</strong>
          <span>{diagnostic.message}</span>
          <small>{diagnostic.importId} / {diagnostic.rawReference ?? 'no raw reference'} / {formatTime(diagnostic.occurredAtUtc)}</small>
        </li>
      ))}
    </ol>
  )
}
