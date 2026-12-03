import { formatAge, formatTime } from '../../lib/format.ts'
import type { SondeTrack } from '../../types.ts'
import './sondes.css'

export function RadioSondePanel({
  sondes,
  actionState,
  onStartImport,
}: {
  sondes: SondeTrack[]
  actionState: string
  onStartImport: () => void
}) {
  return (
    <article className="panel sonde-panel" id="sondes">
      <div className="panel-heading">
        <h2>RadioSonde Telemetry</h2>
        <span>{sondes.length} active sonde(s)</span>
      </div>
      <p className="panel-copy">
        Weather balloon radiosondes (RS41/RS92/DFM/M10) transmit 400-406 MHz narrowband FM telemetry.
      </p>
      <button className="action secondary" type="button" onClick={onStartImport}>
        Start RadioSonde Import
      </button>
      <p className="panel-copy status-line">{actionState}</p>
      {sondes.length === 0 ? (
        <p className="empty-state">No radiosonde tracks active. Run an import to stream telemetry.</p>
      ) : (
        <div className="status-list sonde-list">
          {sondes.map((sonde) => {
            const altFt = sonde.altitudeMeters ? Math.round(sonde.altitudeMeters * 3.28084) : undefined
            return (
              <div key={sonde.serial} className="sonde-card">
                <div className="sonde-card-header">
                  <strong>🎈 {sonde.serial} ({sonde.sondeType ?? 'Radiosonde'})</strong>
                  <span className="sonde-badge">{sonde.burstKill ? 'BURST DETECTED' : 'IN FLIGHT'}</span>
                </div>
                <span>
                  Alt: {sonde.altitudeMeters?.toLocaleString() ?? 'n/a'} m ({altFt?.toLocaleString() ?? 'n/a'} ft) / Ascent: {sonde.ascentRateMetersPerSecond != null ? (sonde.ascentRateMetersPerSecond > 0 ? '+' : '') + sonde.ascentRateMetersPerSecond.toFixed(1) + ' m/s' : 'n/a'}
                </span>
                <span>
                  PTU: {sonde.temperatureCelsius?.toFixed(1) ?? 'n/a'} &deg;C / {sonde.humidityPercent?.toFixed(1) ?? 'n/a'} % RH / {sonde.pressureHpa?.toFixed(1) ?? 'n/a'} hPa
                </span>
                <span>
                  Freq: {sonde.frequencyMHz?.toFixed(3) ?? 'n/a'} MHz | Frame #{sonde.frameSequence ?? 'n/a'} | RSSI: {sonde.rssi?.toFixed(1) ?? 'n/a'} dBm
                </span>
                <small>Updated {formatTime(sonde.updatedAtUtc)} ({formatAge(sonde.updatedAtUtc)})</small>
              </div>
            )
          })}
        </div>
      )}
    </article>
  )
}
