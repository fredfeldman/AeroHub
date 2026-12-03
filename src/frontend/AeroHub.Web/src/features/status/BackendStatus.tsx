import type { HealthState } from '../../types.ts'

export function BackendStatus({ health }: { health: HealthState }) {
  if (health.status === 'online') {
    return (
      <div className="status online" aria-label="Backend online">
        <span />
        <div>
          <strong>{health.data.serviceName}</strong>
          <small>{health.data.environment} / v{health.data.version}</small>
        </div>
      </div>
    )
  }

  if (health.status === 'offline') {
    return (
      <div className="status offline" aria-label="Backend offline">
        <span />
        <div>
          <strong>Backend offline</strong>
          <small>{health.message}</small>
        </div>
      </div>
    )
  }

  return (
    <div className="status checking" aria-label="Checking backend">
      <span />
      <div>
        <strong>Checking backend</strong>
        <small>/api/health</small>
      </div>
    </div>
  )
}
