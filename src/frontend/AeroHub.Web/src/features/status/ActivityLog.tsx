export function ActivityLog({ entries }: { entries: string[] }) {
  return (
    <div className="activity-log" aria-label="Recent activity">
      <h3>Recent Activity</h3>
      {entries.length === 0 ? (
        <p className="empty-state">No actions yet.</p>
      ) : (
        <ol>
          {entries.map((entry) => (
            <li key={entry}>{entry}</li>
          ))}
        </ol>
      )}
    </div>
  )
}
