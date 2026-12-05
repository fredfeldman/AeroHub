import { useLiveStores } from '../../realtime/LiveStoresContext.ts'
import { useStore } from '../../realtime/store.ts'
import { formatBytes } from '../../lib/format.ts'

/** Headline counters. Subscribes to its own stores so the panel around it stays still. */
export function OperatorMetrics() {
  const live = useLiveStores()
  const catalog = useStore(live.catalog)
  const operator = useStore(live.operatorDiagnostics)
  const storage = useStore(live.storageSnapshot)
  const metrics = useStore(live.streamMetrics)
  const trackCount = useStore(live.aircraftTracks).length
  const importDiagnosticCount = useStore(live.importDiagnostics).length
  const externalProcessCount = useStore(live.externalProcesses).length

  const rows: Array<[string, string | number]> = [
    ['Sources', catalog.sources.length],
    ['Decoders', operator?.activeDecoders ?? catalog.decoders.length],
    ['Imports', operator?.activeImports ?? catalog.imports.length],
    ['Spectrum frames', metrics?.spectrumFramesProduced ?? 0],
    ['Waterfall rows', metrics?.waterfallRowsProduced ?? 0],
    ['Queue depth', operator?.streamQueueDepth ?? metrics?.queueDepth ?? 0],
    ['Warnings', operator?.activeWarnings ?? importDiagnosticCount],
    ['Aircraft tracks', trackCount],
    ['External processes', externalProcessCount],
    ['Stored messages', storage?.messageCount ?? 0],
    ['Stored tracks', storage?.aircraftTrackCount ?? 0],
    ['Cached positions', storage?.positionSampleCount ?? 0],
    ['Remote ID observations', storage?.remoteIdObservationCount ?? 0],
    ['Storage bytes', formatBytes(operator?.storageBytesUsed ?? storage?.bytesUsed ?? 0)],
  ]

  return (
    <dl className="metrics">
      {rows.map(([label, value]) => (
        <div key={label}>
          <dt>{label}</dt>
          <dd>{value}</dd>
        </div>
      ))}
    </dl>
  )
}
