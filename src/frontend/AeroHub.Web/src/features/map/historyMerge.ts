/**
 * Combines the server's saved positions with the points the map gathered itself, oldest
 * first, keeping the newest `max`. The server supplies what happened before the page loaded;
 * the client points may be newer than the server's last save.
 */
export function mergeHistoryEntries<T extends { atUtc: number }>(client: T[], server: T[], max: number): T[] {
  const byTime = new Map<number, T>()

  for (const entry of server) {
    byTime.set(entry.atUtc, entry)
  }

  for (const entry of client) {
    byTime.set(entry.atUtc, entry)
  }

  return [...byTime.values()].sort((a, b) => a.atUtc - b.atUtc).slice(-max)
}

/** Ids whose newest point is older than the cutoff and that are no longer on the map. */
export function expiredHistoryIds<T extends { atUtc: number }>(history: Map<string, T[]>, visibleIds: Set<string>, cutoffMs: number): string[] {
  return [...history]
    .filter(([id, entries]) => !visibleIds.has(id) && (entries.length === 0 || entries[entries.length - 1].atUtc < cutoffMs))
    .map(([id]) => id)
}
