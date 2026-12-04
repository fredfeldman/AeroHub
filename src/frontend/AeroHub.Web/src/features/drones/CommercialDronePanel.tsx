import { formatAge, formatCoordinate, formatTime } from '../../lib/format.ts'
import type { AircraftTrack, RemoteIdObservation } from '../../types.ts'
import { sortAircraftTracks } from '../aircraft/tracks.ts'

export function CommercialDronePanel({
  tracks,
  observations,
  actionState,
  onStartImport,
}: {
  tracks: AircraftTrack[]
  observations: RemoteIdObservation[]
  actionState: string
  onStartImport: () => void
}) {
  const drones = sortAircraftTracks(tracks.filter((track) => track.remoteIdSerialNumber))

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
      {drones.length === 0 ? (
        <p className="empty-state">No Remote ID drone reports available.</p>
      ) : (
        <div className="aircraft-table" aria-label="Commercial drone tracks">
          {drones.map((drone) => (
            <div key={drone.aircraftIdentifier} className={drone.isStale ? 'aircraft-row stale' : 'aircraft-row'}>
              <strong>{drone.remoteIdSerialNumber}</strong>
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
