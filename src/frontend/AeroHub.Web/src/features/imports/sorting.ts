import type { ExternalDecoderDiagnostic, ExternalDecoderProcess, ImportDiagnostic } from '../../types.ts'

export function sortExternalProcesses(processes: ExternalDecoderProcess[]) {
  return [...processes].sort((left, right) => left.id.localeCompare(right.id))
}

export function sortExternalDiagnostics(diagnostics: ExternalDecoderDiagnostic[]) {
  return [...diagnostics].sort((left, right) => right.occurredAtUtc.localeCompare(left.occurredAtUtc))
}

export function sortDiagnostics(diagnostics: ImportDiagnostic[]) {
  return [...diagnostics].sort((left, right) => right.occurredAtUtc.localeCompare(left.occurredAtUtc))
}
