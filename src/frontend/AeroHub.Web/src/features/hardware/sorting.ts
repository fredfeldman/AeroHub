import type { HardwareSource, HardwareSourceDiagnostic } from '../../types.ts'

export function sortHardwareSources(sources: HardwareSource[]) {
  return [...sources].sort((left, right) => left.id.localeCompare(right.id))
}

export function sortHardwareDiagnostics(diagnostics: HardwareSourceDiagnostic[]) {
  return [...diagnostics].sort((left, right) => right.occurredAtUtc.localeCompare(left.occurredAtUtc))
}
