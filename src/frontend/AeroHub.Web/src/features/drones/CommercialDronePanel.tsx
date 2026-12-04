import { formatAge, formatCoordinate, formatTime } from '../../lib/format.ts'
import type { AircraftTrack, RemoteIdFeedDiagnostic, RemoteIdFeedForm, RemoteIdFeedStatus, RemoteIdObservation } from '../../types.ts'
import { sortAircraftTracks } from '../aircraft/tracks.ts'
import '../imports/imports.css'

export function CommercialDronePanel({
  tracks,
  observations,
  actionState,
  onStartImport,
  feedStatus,
  feedDiagnostics,
  feedForm,
  feedActionState,
  onFeedFormChange,
  onConnectFeed,
  onDisconnectFeed,
}: {
  tracks: AircraftTrack[]
  observations: RemoteIdObservation[]
  actionState: string
  onStartImport: () => void
  feedStatus: RemoteIdFeedStatus | null
  feedDiagnostics: RemoteIdFeedDiagnostic[]
  feedForm: RemoteIdFeedForm
  feedActionState: string
  onFeedFormChange: (form: RemoteIdFeedForm) => void
  onConnectFeed: () => void
  onDisconnectFeed: () => void
}) {
  // By source type: a drone known only by a session ID has no serial number.
  const drones = sortAircraftTracks(tracks.filter((track) => track.sourceType === 'Remote ID drone'))

  return (
    <article className="panel" id="commercial-drones">
      <div className="panel-heading">
        <h2>Commercial Drone Tracking</h2>
        <span>{drones.length} active drone(s)</span>
      </div>
      <p className="panel-copy">
        Remote ID position reports appear on the aircraft map and in this list. Live tracking requires a compatible receiver or feed.
      </p>
      <button className="action secondary" type="button" onClick={onStartImport}>
        Import Remote ID Sample
      </button>
      <p className="panel-copy status-line">{actionState}</p>
      <section className="dump1090-panel" aria-label="DroneAware Remote ID receiver feed">
        <div className="panel-heading compact-heading">
          <h3>DroneAware Receiver Feed</h3>
          <span>{feedStatus?.state ?? 'Offline'}</span>
        </div>
        <p className="panel-copy">Connect to a DroneAware Node local Web UI. The snapshot loads current state; its SSE endpoint streams subsequent decoded reports.</p>
        <div className="dump1090-form">
          <label>
            Base URL
            <input type="url" value={feedForm.baseUrl} placeholder="http://droneaware-node:5000" onChange={(event) => onFeedFormChange({ ...feedForm, baseUrl: event.target.value })} />
          </label>
          <label>
            Snapshot path
            <input type="text" value={feedForm.snapshotPath} onChange={(event) => onFeedFormChange({ ...feedForm, snapshotPath: event.target.value })} />
          </label>
          <label>
            Events path
            <input type="text" value={feedForm.eventsPath} onChange={(event) => onFeedFormChange({ ...feedForm, eventsPath: event.target.value })} />
          </label>
        </div>
        <div className="scenario-actions">
          <button className="action compact-action" type="button" onClick={onConnectFeed} disabled={!feedForm.baseUrl.trim()}>Connect</button>
          <button className="action compact-action secondary" type="button" onClick={onDisconnectFeed} disabled={!feedStatus || feedStatus.state === 'Offline'}>Disconnect</button>
        </div>
        <p className="panel-copy status-line">{feedActionState}{feedStatus?.lastError ? ` / ${feedStatus.lastError}` : ''}</p>
        {feedStatus ? (
          <dl className="metrics compact">
            <div><dt>Accepted observations</dt><dd>{feedStatus.acceptedObservations}</dd></div>
            <div><dt>Rejected observations</dt><dd>{feedStatus.rejectedObservations}</dd></div>
            <div><dt>Last event</dt><dd>{formatTime(feedStatus.lastEventAtUtc)}</dd></div>
          </dl>
        ) : null}
        {feedDiagnostics.length > 0 ? (
          <ol className="diagnostics" aria-label="DroneAware feed diagnostics">
            {feedDiagnostics.slice(0, 5).map((diagnostic) => (
              <li key={diagnostic.id}>
                <strong>{diagnostic.code}</strong>
                <span>{diagnostic.message}</span>
                <small>{diagnostic.severity} / {formatTime(diagnostic.occurredAtUtc)}</small>
              </li>
            ))}
          </ol>
        ) : <p className="empty-state">No DroneAware feed diagnostics.</p>}
      </section>
      {drones.length === 0 ? (
        <p className="empty-state">No Remote ID drone reports available.</p>
      ) : (
        <div className="aircraft-table" aria-label="Commercial drone tracks">
          {drones.map((drone) => (
            <div key={drone.aircraftIdentifier} className={drone.isStale ? 'aircraft-row stale' : 'aircraft-row'}>
              <strong>{drone.remoteIdSerialNumber ?? drone.aircraftIdentifier.replace(/^RID:/, '')}</strong>
              <span>{drone.remoteIdOperationType ?? 'Operation type unknown'} / {drone.confidence}</span>
              <span>Operator ID: {drone.remoteIdOperatorId ?? 'Not provided'}</span>
              <span>{formatCoordinate(drone.latitude, drone.longitude)} / Geodetic: {drone.remoteIdAltitudeGeodeticMeters?.toFixed(1) ?? 'n/a'} m / AGL: {drone.remoteIdHeightAboveGroundMeters?.toFixed(1) ?? 'n/a'} m</span>
              <span>{drone.groundSpeedKnots?.toFixed(0) ?? 'n/a'} kt / {drone.trackDegrees?.toFixed(0) ?? 'n/a'} deg</span>
              <small>{formatAge(drone.updatedAtUtc)} / {drone.provenance.sourceApp ?? 'unknown source'}</small>
            </div>
          ))}
        </div>
      )}
      <div className="panel-heading compact-heading">
        <h3>Recent Remote ID Messages</h3>
        <span>{observations.length}</span>
      </div>
      {observations.length === 0 ? (
        <p className="empty-state">No Remote ID observations received.</p>
      ) : (
        <div className="aircraft-table" aria-label="Recent Remote ID observations">
          {observations.slice(0, 12).map((observation) => (
            <div key={observation.id} className="aircraft-row">
              <strong>{observation.messageType} / {observation.uasId ?? 'UAS ID unavailable'}</strong>
              <span>{observation.uasIdType ?? 'ID type unknown'} / {observation.uaType ?? 'UA type unknown'} / Operator: {observation.operatorId ?? 'n/a'}</span>
              <span>{formatCoordinate(observation.latitude, observation.longitude)} / Geodetic: {observation.altitudeGeodeticMeters?.toFixed(1) ?? 'n/a'} m / AGL: {observation.heightAboveGroundMeters?.toFixed(1) ?? 'n/a'} m</span>
              <span>{observation.groundSpeedMetersPerSecond?.toFixed(1) ?? 'n/a'} m/s / {observation.headingDegrees?.toFixed(0) ?? 'n/a'} deg / vertical {observation.verticalSpeedMetersPerSecond?.toFixed(1) ?? 'n/a'} m/s</span>
              <span>{observation.radio ?? 'radio unknown'} / ch {observation.channel ?? 'n/a'} / {observation.rssi?.toFixed(0) ?? 'n/a'} dBm / {observation.receiverId ?? 'receiver unknown'}</span>
              <span>System area: {observation.areaCount ?? 'n/a'} / radius {observation.areaRadiusMeters?.toFixed(0) ?? 'n/a'} m / floor {observation.areaFloorMeters?.toFixed(0) ?? 'n/a'} m / ceiling {observation.areaCeilingMeters?.toFixed(0) ?? 'n/a'} m</span>
              <small>Accuracy: horizontal {observation.horizontalAccuracyMeters?.toFixed(1) ?? 'n/a'} m / vertical {observation.verticalAccuracyMeters?.toFixed(1) ?? 'n/a'} m / speed {observation.speedAccuracyMetersPerSecond?.toFixed(1) ?? 'n/a'} m/s / direction {observation.directionAccuracyDegrees?.toFixed(0) ?? 'n/a'} deg</small>
              {observation.selfIdText ? <small>Self-ID: {observation.selfIdText}</small> : null}
              <small>{formatTime(observation.receivedAtUtc)} / {observation.validationStatus ?? 'validation unknown'} / authentication: {observation.authenticationStatus ?? 'not reported'} / source reports verified: {observation.authenticationVerifiedBySource === undefined ? 'unknown' : observation.authenticationVerifiedBySource ? 'yes' : 'no'}</small>
              {observation.validationWarnings.length > 0 ? <small>Warnings: {observation.validationWarnings.join('; ')}</small> : null}
            </div>
          ))}
        </div>
      )}
    </article>
  )
}
