export function StorageHistory({ entries }: { entries: string[] }) {
  if (entries.length === 0) {
    return null
  }

  return (
    <ol className="storage-history" aria-label="Storage action history">
      {entries.map((entry) => (
        <li key={entry}>{entry}</li>
      ))}
    </ol>
  )
}
