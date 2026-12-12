import { formatAge, formatTime } from '../../lib/format.ts'
import type { SondeFeedDiagnostic, SondeFeedStatus, SondeTrack } from '../../types.ts'
import '../imports/imports.css'
import './sondes.css'

export function RadioSondePanel({
  sondes,
  actionState,
  onStartImport,
  feedStatus = null,
  feedDiagnostics = [],
  feedUrl = '',
  feedActionState = 'Idle',
  onFeedUrlChange = () => {},
  onConnectFeed = () => {},
  onDisconnectFeed = () => {},
}: {
  sondes: SondeTrack[]
  actionState: string
  onStartImport: () => void
  feedStatus?: SondeFeedStatus | null
  feedDiagnostics?: SondeFeedDiagnostic[]
  feedUrl?: string
  feedActionState?: string
  onFeedUrlChange?: (url: string) => void
  onConnectFeed?: () => void
  onDisconnectFeed?: () => void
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
      <section className="dump1090-panel" aria-label="StratoTrace receiver feed">
        <div className="panel-heading compact-heading">
          <h3>StratoTrace Receiver Feed</h3>
          <span>{feedStatus?.state ?? 'Offline'}</span>
        </div>
        <p className="panel-copy">
          Live sondes from StratoTrace. In StratoTrace, turn on Settings, AeroHub, Share decoded sondes with AeroHub, then connect to the address it shows.
        </p>
        <div className="dump1090-form">
          <label>
            StratoTrace address
            <input type="url" value={feedUrl} placeholder="http://localhost:5158" onChange={(event) => onFeedUrlChange(event.target.value)} />
          </label>
        </div>
        <div className="scenario-actions">
          <button className="action compact-action" type="button" onClick={onConnectFeed} disabled={!feedUrl.trim()}>Connect</button>
          <button className="action compact-action secondary" type="button" onClick={onDisconnectFeed} disabled={!feedStatus || feedStatus.state === 'Offline'}>Disconnect</button>
        </div>
        <p className="panel-copy status-line">{feedActionState}{feedStatus?.lastError ? ` / ${feedStatus.lastError}` : ''}</p>
        {feedStatus ? (
          <dl className="metrics compact">
            <div><dt>Accepted frames</dt><dd>{feedStatus.acceptedFrames}</dd></div>
            <div><dt>Rejected frames</dt><dd>{feedStatus.rejectedFrames}</dd></div>
            <div><dt>Last frame</dt><dd>{formatTime(feedStatus.lastFrameAtUtc)}</dd></div>
          </dl>
        ) : null}
        {feedDiagnostics.length > 0 ? (
          <ol className="diagnostics" aria-label="StratoTrace feed diagnostics">
            {feedDiagnostics.slice(0, 5).map((diagnostic) => (
              <li key={diagnostic.id}>
                <strong>{diagnostic.code}</strong>
                <span>{diagnostic.message}</span>
                <small>{diagnostic.severity} / {formatTime(diagnostic.occurredAtUtc)}</small>
              </li>
            ))}
          </ol>
        ) : null}
      </section>
      {sondes.length === 0 ? (
        <p className="empty-state">No radiosonde tracks active. Connect to StratoTrace for live sondes, or run an import.</p>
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
                <small>Updated {formatTime(sonde.updatedAtUtc)} ({formatAge(sonde.updatedAtUtc)}){sonde.provenance.sourceApp ? ` / ${sonde.provenance.sourceApp}` : ''}</small>
              </div>
            )
          })}
        </div>
      )}
    </article>
  )
}
