import type { RemoteIdFeedDiagnostic } from '../../types.ts'

export function sortRemoteIdFeedDiagnostics(diagnostics: RemoteIdFeedDiagnostic[]) {
  return [...diagnostics].sort((left, right) => right.occurredAtUtc.localeCompare(left.occurredAtUtc))
}
