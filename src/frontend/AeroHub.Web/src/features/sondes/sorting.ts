import type { SondeTrack } from '../../types.ts'

export function sortSondeTracks(sondes: SondeTrack[]) {
  return [...sondes].sort((left, right) => new Date(right.updatedAtUtc).getTime() - new Date(left.updatedAtUtc).getTime())
}
