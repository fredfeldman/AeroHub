import { useLiveStores } from '../../realtime/LiveStoresContext.ts'
import { useStore } from '../../realtime/store.ts'
import { Dump1090Section } from '../imports/Dump1090Section.tsx'
import { OperatorMetrics } from '../status/OperatorMetrics.tsx'
import { StorageSection } from '../storage/StorageSection.tsx'
import { AircraftTrackTable } from './AircraftTrackTable.tsx'

function TrackCount() {
  return <span>{useStore(useLiveStores().aircraftTracks).length} tracks</span>
}

function LiveTrackTable() {
  const live = useLiveStores()
  return <AircraftTrackTable tracks={useStore(live.aircraftTracks)} isLoading={useStore(live.isInitialLoad)} />
}

export function AircraftPanel() {
  return (
    <article className="panel" id="aircraft">
      <div className="panel-heading">
        <h2>Aircraft</h2>
        <TrackCount />
      </div>
      <OperatorMetrics />
      <StorageSection />
      <Dump1090Section />
      <p className="panel-copy status-line">
        See the full-screen <a href="#map">Map</a> section for live aircraft positions.
      </p>
      <LiveTrackTable />
    </article>
  )
}
