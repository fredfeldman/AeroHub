import type { FeederDiagnostic } from '../../types.ts'

export function sortFeederDiagnostics(diagnostics: FeederDiagnostic[]) {
  return [...diagnostics].sort((left, right) => right.occurredAtUtc.localeCompare(left.occurredAtUtc))
}
