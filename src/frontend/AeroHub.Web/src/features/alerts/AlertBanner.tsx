import { useState } from 'react'
import { formatTime } from '../../lib/format.ts'
import { useLiveStores } from '../../realtime/LiveStoresContext.ts'
import { useStore } from '../../realtime/store.ts'
import type { AircraftAlert } from '../../types.ts'
import { describeAlertAircraft } from './alerts.ts'
import './alerts.css'

const CLEARED_REASONS: Record<string, string> = {
  'reported-normal': 'now squawking normally',
  'not-heard': 'no longer heard',
  superseded: 'replaced by a new emergency',
}

function AlertDetails({ alert }: { alert: AircraftAlert }) {
  return (
    <span className="alert-details">
      {alert.aircraftIdentifier}
      {alert.squawk ? ` · squawk ${alert.squawk}` : ''}
      {alert.altitudeFeet !== undefined ? ` · ${alert.altitudeFeet.toLocaleString()} ft` : ''}
      {` · since ${formatTime(alert.raisedAtUtc)}`}
    </span>
  )
}

/**
 * Emergency squawks and ADS-B emergency statuses, above the map. Active alerts are always
 * shown; recently cleared ones are behind a toggle. "Show" selects the aircraft on the map.
 */
export function AlertBanner({ onShowAircraft }: { onShowAircraft: (aircraftIdentifier: string) => void }) {
  const live = useLiveStores()
  const alerts = useStore(live.alerts)
  const [showCleared, setShowCleared] = useState(false)
  const active = alerts.filter((alert) => alert.isActive)
  const cleared = alerts.filter((alert) => !alert.isActive)

  // Screen readers announce changes to a live region that is already on the page, not one
  // inserted already filled; so this one is always rendered, and says only the newest alert.
  const newest = active[0]
  const announcement = (
    <p className="visually-hidden" role="alert" aria-atomic="true">
      {newest ? `Emergency: ${describeAlertAircraft(newest)}, ${newest.description}${newest.squawk && !newest.description.includes(newest.squawk) ? `, squawk ${newest.squawk}` : ''}.` : ''}
    </p>
  )

  if (active.length === 0 && cleared.length === 0) {
    return announcement
  }

  return (
    <section className="alert-banner" aria-label="Aircraft emergency alerts">
      {announcement}
      {active.length === 0 ? <p className="alert-none">No active emergencies.</p> : null}
      <ul>
        {active.map((alert) => (
          <li key={alert.id} className={`alert-row ${alert.severity === 'Critical' ? 'critical' : 'warning'}`}>
            <strong>{describeAlertAircraft(alert)}</strong>
            <span className="alert-description">{alert.description}</span>
            <AlertDetails alert={alert} />
            {alert.latitude !== undefined && alert.longitude !== undefined ? (
              <button className="action compact-action" type="button" onClick={() => onShowAircraft(alert.aircraftIdentifier)}>
                Show
              </button>
            ) : (
              <span className="alert-no-position">no position</span>
            )}
          </li>
        ))}
      </ul>
      {cleared.length > 0 ? (
        <>
          <button className="alert-history-toggle" type="button" onClick={() => setShowCleared((current) => !current)} aria-expanded={showCleared}>
            {showCleared ? 'Hide' : 'Show'} {cleared.length} recently cleared
          </button>
          {showCleared ? (
            <ul className="alert-history">
              {cleared.map((alert) => (
                <li key={alert.id} className="alert-row cleared">
                  <strong>{describeAlertAircraft(alert)}</strong>
                  <span className="alert-description">{alert.description}</span>
                  <span className="alert-details">
                    cleared {alert.clearedAtUtc ? formatTime(alert.clearedAtUtc) : ''}
                    {alert.clearedReason ? `, ${CLEARED_REASONS[alert.clearedReason] ?? alert.clearedReason}` : ''}
                  </span>
                </li>
              ))}
            </ul>
          ) : null}
        </>
      ) : null}
    </section>
  )
}
