import { HubConnectionBuilder, HubConnectionState } from '@microsoft/signalr'
import { useEffect, useMemo, useState } from 'react'
import { apiPath, getJson, requireJson, send } from './api/http.ts'
import { createRfStream } from './features/rf/rfStream.ts'
import { AircraftListPanel } from './features/aircraft/AircraftListPanel.tsx'
import { AircraftTrackTable } from './features/aircraft/AircraftTrackTable.tsx'
import { AIRCRAFT_CLASS_COLORS, ALL_AIRCRAFT_CLASSES, classifyAircraft } from './features/aircraft/classify.ts'
import { exportTracksAsCsv, exportTracksAsGeoJson } from './features/aircraft/export.ts'
import { mergeAircraftTracks, sortAircraftTracks, sortRemoteIdObservations } from './features/aircraft/tracks.ts'
import { CommercialDronePanel } from './features/drones/CommercialDronePanel.tsx'
import { FeederPanel } from './features/feeders/FeederPanel.tsx'
import { sortFeederDiagnostics } from './features/feeders/sorting.ts'
import { HardwareSourcePanel } from './features/hardware/HardwareSourcePanel.tsx'
import { sortHardwareDiagnostics, sortHardwareSources } from './features/hardware/sorting.ts'
import { Dump1090Panel } from './features/imports/Dump1090Panel.tsx'
import { ExternalDecoderPanel } from './features/imports/ExternalDecoderPanel.tsx'
import { ImportDiagnostics } from './features/imports/ImportDiagnostics.tsx'
import { sortDiagnostics, sortExternalDiagnostics, sortExternalProcesses } from './features/imports/sorting.ts'
import { AircraftMap } from './features/map/AircraftMap.tsx'
import { MessageDetail } from './features/messages/MessageDetail.tsx'
import { MessageList } from './features/messages/MessageList.tsx'
import { sortMessages } from './features/messages/sortMessages.ts'
import { SpectrumCanvas } from './features/rf/SpectrumCanvas.tsx'
import { WaterfallCanvas } from './features/rf/WaterfallCanvas.tsx'
import { DecoderSettingsPanel } from './features/settings/DecoderSettingsPanel.tsx'
import { RadioSondePanel } from './features/sondes/RadioSondePanel.tsx'
import { sortSondeTracks } from './features/sondes/sorting.ts'
import { ActivityLog } from './features/status/ActivityLog.tsx'
import { BackendStatus } from './features/status/BackendStatus.tsx'
import { HubStatusBadge } from './features/status/HubStatusBadge.tsx'
import { StorageHistory } from './features/storage/StorageHistory.tsx'
import { WefaxCanvas } from './features/wefax/WefaxCanvas.tsx'
import { WefaxStatus } from './features/wefax/WefaxStatus.tsx'
import { formatBytes } from './lib/format.ts'
import type { AircraftClass, AircraftTrack, DecoderSettings, DecoderState, Dump1090ConnectionSnapshot, Dump1090FormState, ExternalDecoderDiagnostic, ExternalDecoderProcess, FeederDiagnostic, FeederStatus, HardwareSource, HardwareSourceDiagnostic, HealthState, HealthStatus, ImportDiagnostic, ImportState, Navaid, NormalizedAviationMessage, OperatorDiagnostics, RemoteIdObservation, RuntimeCatalog, RuntimeSource, SondeTrack, SourceState, SpectrumFrame, StorageSnapshot, StreamMetrics, WaterfallRows, WefaxDecoderState, WefaxImageLine, WefaxLineBatch, WefaxSyncState } from './types.ts'
import 'leaflet/dist/leaflet.css'
import './App.css'

function App() {
  const [health, setHealth] = useState<HealthState>({ status: 'checking' })
  const [operatorDiagnostics, setOperatorDiagnostics] = useState<OperatorDiagnostics | null>(null)
  const [catalog, setCatalog] = useState<RuntimeCatalog>({ sources: [], decoders: [], imports: [] })
  const [importDiagnostics, setImportDiagnostics] = useState<ImportDiagnostic[]>([])
  const [externalProcesses, setExternalProcesses] = useState<ExternalDecoderProcess[]>([])
  const [externalDiagnostics, setExternalDiagnostics] = useState<ExternalDecoderDiagnostic[]>([])
  const [messages, setMessages] = useState<NormalizedAviationMessage[]>([])
  // Spectrum and waterfall data change many times a second, so they live outside React
  // state; the canvases subscribe to this stream and repaint themselves.
  const [rfStream] = useState(createRfStream)
  const [streamMetrics, setStreamMetrics] = useState<StreamMetrics | null>(null)
  const [aircraftTracks, setAircraftTracks] = useState<AircraftTrack[]>([])
  const [remoteIdObservations, setRemoteIdObservations] = useState<RemoteIdObservation[]>([])
  const [remoteIdImportState, setRemoteIdImportState] = useState('Idle')
  const [sondeTracks, setSondeTracks] = useState<SondeTrack[]>([])
  const [navaids, setNavaids] = useState<Navaid[]>([])
  const [selectedAircraftId, setSelectedAircraftId] = useState<string | null>(null)
  const [showFlightTrack, setShowFlightTrack] = useState(true)
  const [showRangeRings, setShowRangeRings] = useState(true)
  const [showNavaids, setShowNavaids] = useState(true)
  const [showClustering, setShowClustering] = useState(true)
  const [showLastHourOnly, setShowLastHourOnly] = useState(true)
  const [followSelectedAircraft, setFollowSelectedAircraft] = useState(false)
  const [classFilter, setClassFilter] = useState<AircraftClass[]>(ALL_AIRCRAFT_CLASSES)
  const [positionOnlyFilter, setPositionOnlyFilter] = useState(false)
  const [minAltitudeFilter, setMinAltitudeFilter] = useState('')
  const [maxAltitudeFilter, setMaxAltitudeFilter] = useState('')
  const [nowTick, setNowTick] = useState(() => Date.now())
  const [wefaxState, setWefaxState] = useState<WefaxDecoderState | null>(null)
  const [wefaxLines, setWefaxLines] = useState<WefaxImageLine[]>([])
  const [wefaxReplayState, setWefaxReplayState] = useState('Idle')
  const [wefaxInverted, setWefaxInverted] = useState(false)
  const [wefaxSlant, setWefaxSlant] = useState(0)
  const [storageSnapshot, setStorageSnapshot] = useState<StorageSnapshot | null>(null)
  const [storageActionState, setStorageActionState] = useState('Idle')
  const [storageHistory, setStorageHistory] = useState<string[]>([])
  const [hardwareSources, setHardwareSources] = useState<HardwareSource[]>([])
  const [hardwareDiagnostics, setHardwareDiagnostics] = useState<HardwareSourceDiagnostic[]>([])
  const [hardwareActionState, setHardwareActionState] = useState('Idle')
  const [dump1090Status, setDump1090Status] = useState<Dump1090ConnectionSnapshot | null>(null)
  const [dump1090Diagnostics, setDump1090Diagnostics] = useState<ImportDiagnostic[]>([])
  const [dump1090Form, setDump1090Form] = useState<Dump1090FormState>({ host: '', port: 8080, jsonPath: '/data/aircraft.json', pollIntervalSeconds: 5 })
  const [dump1090ActionState, setDump1090ActionState] = useState('Idle')
  const [feeders, setFeeders] = useState<FeederStatus[]>([])
  const [feederDiagnostics, setFeederDiagnostics] = useState<FeederDiagnostic[]>([])
  const [feederActionState, setFeederActionState] = useState('Idle')
  const [decoderSettings, setDecoderSettings] = useState<DecoderSettings | null>(null)
  const [settingsActionState, setSettingsActionState] = useState('Idle')
  const [isInitialLoad, setIsInitialLoad] = useState(true)
  const [activityLog, setActivityLog] = useState<string[]>([])
  const [selectedMessageId, setSelectedMessageId] = useState<string | null>(null)
  const [messageFilter, setMessageFilter] = useState('all')
  const [hubState, setHubState] = useState<HubConnectionState>(HubConnectionState.Disconnected)
  const [replayState, setReplayState] = useState('Idle')
  const [importState, setImportState] = useState('Idle')
  const [adsbImportState, setAdsbImportState] = useState('Idle')
  const [satcomImportState, setSatcomImportState] = useState('Idle')
  const [radiosondeImportState, setRadiosondeImportState] = useState('Idle')
  const [externalImportState, setExternalImportState] = useState('Idle')
  const [externalProcessState, setExternalProcessState] = useState('Idle')
  const [streamState, setStreamState] = useState('Idle')
  const filteredMessages = messages.filter((message) => {
    if (messageFilter === 'all') {
      return true
    }

    if (messageFilter === 'warnings') {
      return message.warnings.length > 0
    }

    return message.confidence === messageFilter
  })
  const selectedMessage = messages.find((message) => message.id === selectedMessageId) ?? filteredMessages[0]

  const mapTracks = useMemo(() => {
    const cutoff = nowTick - 60 * 60 * 1000
    const minAltitude = minAltitudeFilter === '' ? undefined : Number(minAltitudeFilter)
    const maxAltitude = maxAltitudeFilter === '' ? undefined : Number(maxAltitudeFilter)

    return aircraftTracks.filter((track) => {
      if (showLastHourOnly && new Date(track.updatedAtUtc).getTime() < cutoff) {
        return false
      }

      if (!classFilter.includes(classifyAircraft(track))) {
        return false
      }

      if (positionOnlyFilter && (track.latitude == null || track.longitude == null)) {
        return false
      }

      if (minAltitude !== undefined && (track.altitudeFeet === undefined || track.altitudeFeet < minAltitude)) {
        return false
      }

      if (maxAltitude !== undefined && (track.altitudeFeet === undefined || track.altitudeFeet > maxAltitude)) {
        return false
      }

      return true
    })
  }, [aircraftTracks, showLastHourOnly, nowTick, classFilter, positionOnlyFilter, minAltitudeFilter, maxAltitudeFilter])

  useEffect(() => {
    const interval = window.setInterval(() => setNowTick(Date.now()), 30000)
    return () => window.clearInterval(interval)
  }, [])

  function logActivity(message: string) {
    const timestamp = new Date().toLocaleTimeString()
    setActivityLog((current) => [`${timestamp} — ${message}`, ...current].slice(0, 8))
  }

  function toggleClassFilter(aircraftClass: AircraftClass) {
    setClassFilter((current) =>
      current.includes(aircraftClass) ? current.filter((item) => item !== aircraftClass) : [...current, aircraftClass],
    )
  }

  useEffect(() => {
    const controller = new AbortController()

    async function loadStartupState() {
      try {
        const [healthData, operatorData, sourcesData, decodersData, importsData, diagnosticsData, messagesData, streamMetricsData, aircraftData, remoteIdObservationsData, externalData, externalDiagnosticsData, wefaxData, storageData, hardwareSourcesData, hardwareDiagnosticsData, dump1090StatusData, dump1090DiagnosticsData, sondesData, navaidsData, feedersData, feederDiagnosticsData, settingsData] = await Promise.all([
          requireJson<HealthStatus>('/api/health', controller.signal),
          getJson<OperatorDiagnostics>('/api/diagnostics/operator', controller.signal),
          getJson<RuntimeSource[]>('/api/sources', controller.signal),
          getJson<DecoderState[]>('/api/decoders', controller.signal),
          getJson<ImportState[]>('/api/imports', controller.signal),
          getJson<ImportDiagnostic[]>('/api/imports/diagnostics', controller.signal),
          getJson<NormalizedAviationMessage[]>('/api/messages/recent', controller.signal),
          getJson<StreamMetrics>('/api/streams/synthetic/metrics', controller.signal),
          getJson<AircraftTrack[]>('/api/aircraft', controller.signal),
          getJson<RemoteIdObservation[]>('/api/remote-id/observations?limit=100', controller.signal),
          getJson<ExternalDecoderProcess[]>('/api/external-decoders', controller.signal),
          getJson<ExternalDecoderDiagnostic[]>('/api/external-decoders/diagnostics', controller.signal),
          getJson<WefaxDecoderState>('/api/wefax/state', controller.signal),
          getJson<StorageSnapshot>('/api/storage', controller.signal),
          getJson<HardwareSource[]>('/api/hardware-sources', controller.signal),
          getJson<HardwareSourceDiagnostic[]>('/api/hardware-sources/diagnostics', controller.signal),
          getJson<Dump1090ConnectionSnapshot>('/api/imports/dump1090/status', controller.signal),
          getJson<ImportDiagnostic[]>('/api/imports/dump1090/diagnostics', controller.signal),
          getJson<SondeTrack[]>('/api/sondes', controller.signal),
          getJson<Navaid[]>('/api/navaids?maxDistanceMiles=200', controller.signal),
          getJson<FeederStatus[]>('/api/feeders', controller.signal),
          getJson<FeederDiagnostic[]>('/api/feeders/diagnostics', controller.signal),
          getJson<DecoderSettings>('/api/settings', controller.signal),
        ])

        setHealth({ status: 'online', data: healthData })
        setOperatorDiagnostics(operatorData)
        setCatalog({
          sources: sourcesData ?? [],
          decoders: decodersData ?? [],
          imports: importsData ?? [],
        })
        setImportDiagnostics(diagnosticsData ?? [])
        setMessages(messagesData === null ? [] : sortMessages(messagesData))
        setStreamMetrics(streamMetricsData)
        setAircraftTracks(aircraftData === null ? [] : sortAircraftTracks(aircraftData))
        setRemoteIdObservations(remoteIdObservationsData === null ? [] : sortRemoteIdObservations(remoteIdObservationsData))
        setExternalProcesses(externalData === null ? [] : sortExternalProcesses(externalData))
        setExternalDiagnostics(externalDiagnosticsData === null ? [] : sortExternalDiagnostics(externalDiagnosticsData))
        setWefaxState(wefaxData)
        setStorageSnapshot(storageData)
        setHardwareSources(hardwareSourcesData === null ? [] : sortHardwareSources(hardwareSourcesData))
        setHardwareDiagnostics(hardwareDiagnosticsData === null ? [] : sortHardwareDiagnostics(hardwareDiagnosticsData))
        setDump1090Status(dump1090StatusData)
        setDump1090Diagnostics(dump1090DiagnosticsData === null ? [] : sortDiagnostics(dump1090DiagnosticsData))
        setSondeTracks(sondesData === null ? [] : sortSondeTracks(sondesData))
        setNavaids(navaidsData ?? [])
        setFeeders(feedersData ?? [])
        setFeederDiagnostics(feederDiagnosticsData === null ? [] : sortFeederDiagnostics(feederDiagnosticsData))
        setDecoderSettings(settingsData)
      } catch (error) {
        if (!controller.signal.aborted) {
          setHealth({
            status: 'offline',
            message: error instanceof Error ? error.message : 'Backend is offline',
          })
        }
      } finally {
        if (!controller.signal.aborted) {
          setIsInitialLoad(false)
        }
      }
    }

    void loadStartupState()

    return () => controller.abort()
  }, [])

  useEffect(() => {
    let disposed = false
    const connection = new HubConnectionBuilder()
      .withUrl('/hubs/aerohub')
      .withAutomaticReconnect()
      .build()

    connection.on('message.snapshot', (snapshot: NormalizedAviationMessage[]) => {
      setMessages(sortMessages(snapshot))
    })

    connection.on('message.received', (message: NormalizedAviationMessage) => {
      setMessages((current) => sortMessages([message, ...current.filter((item) => item.id !== message.id)]).slice(0, 25))
    })

    connection.on('import.diagnostic.snapshot', (snapshot: ImportDiagnostic[]) => {
      setImportDiagnostics(sortDiagnostics(snapshot))
    })

    connection.on('import.diagnostic', (diagnostic: ImportDiagnostic) => {
      setImportDiagnostics((current) => sortDiagnostics([diagnostic, ...current.filter((item) => item.id !== diagnostic.id)]).slice(0, 25))
    })

    connection.on('import.updated', (updated: ImportState) => {
      setCatalog((current) => ({
        ...current,
        imports: [...current.imports.filter((item) => item.id !== updated.id), updated].sort((left, right) => left.id.localeCompare(right.id)),
      }))
    })

    connection.on('spectrum.frame', (frame: SpectrumFrame) => {
      rfStream.pushFrame(frame)
    })

    connection.on('waterfall.rows', (rows: WaterfallRows) => {
      rfStream.pushRows(rows.rows)
    })

    connection.on('stream.metrics', (metrics: StreamMetrics) => {
      setStreamMetrics(metrics)
    })

    connection.on('aircraft.snapshot', (snapshot: AircraftTrack[]) => {
      setAircraftTracks(sortAircraftTracks(snapshot))
    })

    // The backend coalesces track updates and sends the latest per aircraft a few times a
    // second, so a busy sky costs one state update per batch rather than one per aircraft.
    connection.on('aircraft.batch', (batch: AircraftTrack[]) => {
      setAircraftTracks((current) => mergeAircraftTracks(current, batch))
    })

    connection.on('remote-id.observation.snapshot', (snapshot: RemoteIdObservation[]) => {
      setRemoteIdObservations(sortRemoteIdObservations(snapshot))
    })

    connection.on('remote-id.observation', (observation: RemoteIdObservation) => {
      setRemoteIdObservations((current) => sortRemoteIdObservations([observation, ...current.filter((item) => item.id !== observation.id)]).slice(0, 100))
    })

    connection.on('sonde.snapshot', (snapshot: SondeTrack[]) => {
      setSondeTracks(sortSondeTracks(snapshot))
    })

    connection.on('sonde.updated', (track: SondeTrack) => {
      setSondeTracks((current) => sortSondeTracks([track, ...current.filter((item) => item.serial !== track.serial)]))
    })

    connection.on('external.snapshot', (snapshot: ExternalDecoderProcess[]) => {
      setExternalProcesses(sortExternalProcesses(snapshot))
    })

    connection.on('external.diagnostic.snapshot', (snapshot: ExternalDecoderDiagnostic[]) => {
      setExternalDiagnostics(sortExternalDiagnostics(snapshot))
    })

    connection.on('external.updated', (updated: ExternalDecoderProcess) => {
      setExternalProcesses((current) => sortExternalProcesses([...current.filter((item) => item.id !== updated.id), updated]))
    })

    connection.on('external.diagnostic', (diagnostic: ExternalDecoderDiagnostic) => {
      setExternalDiagnostics((current) => sortExternalDiagnostics([diagnostic, ...current.filter((item) => item.id !== diagnostic.id)]).slice(0, 25))
    })

    connection.on('wefax.state', (state: WefaxDecoderState) => {
      setWefaxState(state)
      setWefaxInverted(state.isInverted)
      setWefaxSlant(state.slantCorrection)
    })

    connection.on('wefax.lines', (batch: WefaxLineBatch) => {
      setWefaxState(batch.state)
      setWefaxLines((current) => [...current, ...batch.lines].slice(-140))
    })

    connection.on('hardware.snapshot', (snapshot: HardwareSource[]) => {
      setHardwareSources(sortHardwareSources(snapshot))
    })

    connection.on('hardware.updated', (updated: HardwareSource) => {
      setHardwareSources((current) => sortHardwareSources([...current.filter((item) => item.id !== updated.id), updated]))
    })

    connection.on('hardware.diagnostic.snapshot', (snapshot: HardwareSourceDiagnostic[]) => {
      setHardwareDiagnostics(sortHardwareDiagnostics(snapshot))
    })

    connection.on('hardware.diagnostic', (diagnostic: HardwareSourceDiagnostic) => {
      setHardwareDiagnostics((current) => sortHardwareDiagnostics([diagnostic, ...current.filter((item) => item.id !== diagnostic.id)]).slice(0, 25))
    })

    connection.on('dump1090.snapshot', (snapshot: Dump1090ConnectionSnapshot) => {
      setDump1090Status(snapshot)
    })

    connection.on('dump1090.updated', (snapshot: Dump1090ConnectionSnapshot) => {
      setDump1090Status(snapshot)
    })

    connection.on('dump1090.diagnostic.snapshot', (snapshot: ImportDiagnostic[]) => {
      setDump1090Diagnostics(sortDiagnostics(snapshot))
    })

    connection.on('dump1090.diagnostic', (diagnostic: ImportDiagnostic) => {
      setDump1090Diagnostics((current) => sortDiagnostics([diagnostic, ...current.filter((item) => item.id !== diagnostic.id)]).slice(0, 25))
    })

    connection.on('feeder.snapshot', (snapshot: FeederStatus[]) => {
      setFeeders(snapshot)
    })

    connection.on('feeder.updated', (updated: FeederStatus) => {
      setFeeders((current) => [...current.filter((item) => item.id !== updated.id), updated].sort((a, b) => a.id.localeCompare(b.id)))
    })

    connection.on('feeder.diagnostic.snapshot', (snapshot: FeederDiagnostic[]) => {
      setFeederDiagnostics(sortFeederDiagnostics(snapshot))
    })

    connection.on('feeder.diagnostic', (diagnostic: FeederDiagnostic) => {
      setFeederDiagnostics((current) => sortFeederDiagnostics([diagnostic, ...current.filter((item) => item.id !== diagnostic.id)]).slice(0, 25))
    })

    connection.on('settings.snapshot', (snapshot: DecoderSettings) => {
      setDecoderSettings(snapshot)
    })

    connection.on('settings.updated', (updated: DecoderSettings) => {
      setDecoderSettings(updated)
    })

    connection.onreconnecting(() => {
      if (!disposed) {
        setHubState(HubConnectionState.Reconnecting)
        logActivity('Live updates disconnected, reconnecting\u2026')
      }
    })
    connection.onreconnected(() => {
      if (!disposed) {
        setHubState(HubConnectionState.Connected)
        logActivity('Live updates reconnected')
      }
      void requestSnapshots()
    })
    connection.onclose(() => {
      if (!disposed) {
        setHubState(HubConnectionState.Disconnected)
      }
    })

    async function requestSnapshots() {
      await connection.invoke('GetRecentMessages', 50)
      await connection.invoke('GetRecentImportDiagnostics', 50)
      await connection.invoke('GetStreamMetrics')
      await connection.invoke('GetAircraftTracks')
      await connection.invoke('GetRemoteIdObservations', 100)
      await connection.invoke('GetSondeTracks')
      await connection.invoke('GetExternalDecoderProcesses')
      await connection.invoke('GetExternalDecoderDiagnostics', 50)
      await connection.invoke('GetWefaxState')
      await connection.invoke('GetHardwareSources')
      await connection.invoke('GetHardwareSourceDiagnostics', 50)
      await connection.invoke('GetDump1090Status')
      await connection.invoke('GetDump1090Diagnostics', 50)
      await connection.invoke('GetFeeders')
      await connection.invoke('GetFeederDiagnostics', 50)
      await connection.invoke('GetSettings')
    }

    async function start() {
      try {
        await connection.start()
        if (disposed) {
          await connection.stop()
          return
        }

        setHubState(connection.state)
        await requestSnapshots()
      } catch {
        if (!disposed) {
          setHubState(HubConnectionState.Disconnected)
        }
      }
    }

    const startHandle = setTimeout(() => {
      void start()
    }, 0)

    return () => {
      disposed = true
      clearTimeout(startHandle)
      void connection.stop()
    }
  }, [rfStream])

  async function replayAcarsFixture() {
    setReplayState('Publishing fixture')

    try {
      const response = await send('/api/fixtures/replay/acars')

      if (!response.ok) {
        throw new Error(`Replay failed with ${response.status}`)
      }

      const result = (await response.json()) as { fixtureName: string; publishedMessages: number }
      setReplayState(`${result.fixtureName}: ${result.publishedMessages} messages`)
      await refreshRecentMessages()
      await refreshStorageSnapshot()
    } catch (error) {
      setReplayState(error instanceof Error ? error.message : 'Replay failed')
    }
  }

  async function startNdjsonImport() {
    setImportState('Importing NDJSON')

    try {
      const response = await send('/api/imports/local-acars-ndjson/start')

      if (!response.ok) {
        throw new Error(`Import failed with ${response.status}`)
      }

      const result = (await response.json()) as { acceptedRecords: number; rejectedRecords: number }
      setImportState(`${result.acceptedRecords} accepted / ${result.rejectedRecords} quarantined`)
      await refreshRecentMessages()
      await refreshImports()
      await refreshImportDiagnostics()
      await refreshStorageSnapshot()
    } catch (error) {
      setImportState(error instanceof Error ? error.message : 'Import failed')
    }
  }

  async function startAdsbImport() {
    setAdsbImportState('Importing ADS-B')

    try {
      const response = await send('/api/imports/local-adsb-readsb-json/start')

      if (!response.ok) {
        throw new Error(`ADS-B import failed with ${response.status}`)
      }

      const result = (await response.json()) as { acceptedRecords: number; rejectedRecords: number }
      setAdsbImportState(`${result.acceptedRecords} tracks / ${result.rejectedRecords} quarantined`)
      await refreshAircraftTracks()
      await refreshImports()
      await refreshImportDiagnostics()
      await refreshStorageSnapshot()
    } catch (error) {
      setAdsbImportState(error instanceof Error ? error.message : 'ADS-B import failed')
    }
  }

  async function startRemoteIdImport() {
    setRemoteIdImportState('Importing Remote ID reports')

    try {
      const response = await send('/api/imports/local-remote-id-json/start')

      if (!response.ok) {
        throw new Error(`Remote ID import failed with ${response.status}`)
      }

      const result = (await response.json()) as { acceptedRecords: number; rejectedRecords: number }
      setRemoteIdImportState(`${result.acceptedRecords} drone tracks / ${result.rejectedRecords} quarantined`)
      await refreshAircraftTracks()
      await refreshRemoteIdObservations()
      await refreshImports()
      await refreshImportDiagnostics()
      await refreshStorageSnapshot()
    } catch (error) {
      setRemoteIdImportState(error instanceof Error ? error.message : 'Remote ID import failed')
    }
  }

  async function startSatcomImport() {
    setSatcomImportState('Importing SATCOM')

    try {
      const response = await send('/api/imports/sample-satcom-json/start')

      if (!response.ok) {
        throw new Error(`SATCOM import failed with ${response.status}`)
      }

      const result = (await response.json()) as { acceptedRecords: number; rejectedRecords: number }
      setSatcomImportState(`${result.acceptedRecords} accepted / ${result.rejectedRecords} quarantined`)
      await refreshRecentMessages()
      await refreshAircraftTracks()
      await refreshImports()
      await refreshImportDiagnostics()
      await refreshStorageSnapshot()
    } catch (error) {
      setSatcomImportState(error instanceof Error ? error.message : 'SATCOM import failed')
    }
  }

  async function startRadiosondeImport() {
    setRadiosondeImportState('Importing RadioSonde telemetry')

    try {
      const response = await send('/api/imports/local-radiosonde-json/start')

      if (!response.ok) {
        throw new Error(`RadioSonde import failed with ${response.status}`)
      }

      const result = (await response.json()) as { acceptedRecords: number; rejectedRecords: number }
      setRadiosondeImportState(`${result.acceptedRecords} sondes / ${result.rejectedRecords} quarantined`)
      await refreshSondeTracks()
      await refreshImports()
      await refreshImportDiagnostics()
      await refreshStorageSnapshot()
    } catch (error) {
      setRadiosondeImportState(error instanceof Error ? error.message : 'RadioSonde import failed')
    }
  }

  async function startExternalImport(importId: string, label: string) {
    setExternalImportState(`Importing ${label}`)

    try {
      const response = await send(apiPath`/api/imports/${importId}/start`)

      if (!response.ok) {
        throw new Error(`${label} import failed with ${response.status}`)
      }

      const result = (await response.json()) as { acceptedRecords: number; rejectedRecords: number }
      setExternalImportState(`${label}: ${result.acceptedRecords} accepted / ${result.rejectedRecords} quarantined`)
      await refreshRecentMessages()
      await refreshImports()
      await refreshImportDiagnostics()
      await refreshStorageSnapshot()
    } catch (error) {
      setExternalImportState(error instanceof Error ? error.message : `${label} import failed`)
    }
  }

  async function simulateExternalProcess(processId: string, scenario: string) {
    if ((scenario === 'crash' || scenario === 'restart-limit') && !window.confirm(`Simulate "${scenario}" for ${processId}? This will affect its restart count and health state.`)) {
      return
    }

    setExternalProcessState(`${processId}: ${scenario}`)

    try {
      const response = await send(apiPath`/api/external-decoders/${processId}/simulate/${scenario}`)

      if (!response.ok) {
        throw new Error(`Simulation failed with ${response.status}`)
      }

      const result = (await response.json()) as { processId: string; scenario: string; state: SourceState; restartCount: number }
      const message = `${result.processId}: ${result.state} after ${result.scenario}`
      setExternalProcessState(message)
      logActivity(`external process ${message}`)
      await refreshExternalProcesses()
      await refreshExternalDiagnostics()
    } catch (error) {
      const message = error instanceof Error ? error.message : 'Simulation failed'
      setExternalProcessState(message)
      logActivity(`external process simulation failed: ${message}`)
    }
  }

  async function replaySyntheticStream(speedMultiplier: number) {
    setStreamState(`Replaying ${speedMultiplier}x`)

    try {
      const response = await send(apiPath`/api/streams/synthetic/replay?speedMultiplier=${speedMultiplier}`)

      if (!response.ok) {
        throw new Error(`Synthetic replay failed with ${response.status}`)
      }

      const result = (await response.json()) as { spectrumFramesProduced: number; waterfallRowsProduced: number }
      setStreamState(`${speedMultiplier}x replay: ${result.spectrumFramesProduced} spectrum / ${result.waterfallRowsProduced} waterfall`)
      await refreshStreamMetrics()
    } catch (error) {
      setStreamState(error instanceof Error ? error.message : 'Synthetic replay failed')
    }
  }

  async function replayWefax(partial: boolean) {
    setWefaxReplayState(partial ? 'Replaying partial WEFAX' : 'Replaying WEFAX')
    setWefaxLines([])

    try {
      const response = await send(apiPath`/api/wefax/replay?lineCount=${partial ? 48 : 96}&partial=${partial}`)

      if (!response.ok) {
        throw new Error(`WEFAX replay failed with ${response.status}`)
      }

      const result = (await response.json()) as { linesPublished: number; finalSyncState: WefaxSyncState; isPartial: boolean }
      setWefaxReplayState(`${result.linesPublished} lines / ${result.finalSyncState}${result.isPartial ? ' / partial' : ''}`)
      await refreshWefaxState()
    } catch (error) {
      setWefaxReplayState(error instanceof Error ? error.message : 'WEFAX replay failed')
    }
  }

  async function updateWefaxControls(isInverted: boolean, slantCorrection: number) {
    setWefaxInverted(isInverted)
    setWefaxSlant(slantCorrection)

    const response = await send(apiPath`/api/wefax/controls?isInverted=${isInverted}&slantCorrection=${slantCorrection}`)

    if (response.ok) {
      setWefaxState((await response.json()) as WefaxDecoderState)
    }
  }

  async function refreshFeeders() {
    const data = await getJson<FeederStatus[]>('/api/feeders')

    if (data !== null) {
      setFeeders(data)
    }
  }

  async function refreshFeederDiagnostics() {
    const data = await getJson<FeederDiagnostic[]>('/api/feeders/diagnostics')

    if (data !== null) {
      setFeederDiagnostics(sortFeederDiagnostics(data))
    }
  }

  async function updateDecoderSettings(newSettings: DecoderSettings) {
    setSettingsActionState('Saving settings\u2026')

    try {
      const response = await send('/api/settings', newSettings, 'PUT')

      if (!response.ok) {
        throw new Error(`Failed to save settings: ${response.status}`)
      }

      const saved = (await response.json()) as DecoderSettings
      setDecoderSettings(saved)
      setSettingsActionState('Settings saved')
      logActivity('Decoder settings updated & persisted')
      await refreshSettings()
    } catch (error) {
      setSettingsActionState(error instanceof Error ? error.message : 'Save failed')
    }
  }

  async function refreshSettings() {
    const data = await getJson<DecoderSettings>('/api/settings')

    if (data !== null) {
      setDecoderSettings(data)
    }
  }

  async function startFeeder(feederId: string) {
    setFeederActionState(`Starting ${feederId}`)

    try {
      const response = await send('/api/feeders/start', { feederId })

      if (!response.ok) {
        throw new Error(`Feeder start failed with ${response.status}`)
      }

      setFeederActionState('Feeder started')
      await refreshFeeders()
      await refreshFeederDiagnostics()
    } catch (error) {
      setFeederActionState(error instanceof Error ? error.message : 'Feeder start failed')
    }
  }

  async function stopFeeder(feederId: string) {
    setFeederActionState(`Stopping ${feederId}`)

    try {
      const response = await send(apiPath`/api/feeders/${feederId}/stop`)

      if (!response.ok) {
        throw new Error(`Feeder stop failed with ${response.status}`)
      }

      setFeederActionState('Feeder stopped')
      await refreshFeeders()
      await refreshFeederDiagnostics()
    } catch (error) {
      setFeederActionState(error instanceof Error ? error.message : 'Feeder stop failed')
    }
  }

  async function sendFeederTest(feederId: string) {
    setFeederActionState(`Sending test frame to ${feederId}`)

    try {
      const response = await send(apiPath`/api/feeders/${feederId}/test`)

      if (!response.ok) {
        throw new Error(`Feeder test failed with ${response.status}`)
      }

      setFeederActionState('Test frame sent')
      await refreshFeeders()
      await refreshFeederDiagnostics()
    } catch (error) {
      setFeederActionState(error instanceof Error ? error.message : 'Feeder test failed')
    }
  }

  async function refreshRecentMessages() {
    const data = await getJson<NormalizedAviationMessage[]>('/api/messages/recent')

    if (data !== null) {
      setMessages(sortMessages(data))
    }
  }

  async function connectDump1090() {
    if (!dump1090Form.host.trim()) {
      setDump1090ActionState('A host is required.')
      return
    }

    setDump1090ActionState(`Connecting to ${dump1090Form.host}:${dump1090Form.port}\u2026`)

    try {
      const response = await send('/api/imports/dump1090/connect', dump1090Form)

      if (!response.ok) {
        throw new Error(`Connect failed with ${response.status}`)
      }

      const result = (await response.json()) as Dump1090ConnectionSnapshot
      setDump1090Status(result)
      const message = `Connected to ${result.host}:${result.port}${result.jsonPath ?? ''}`
      setDump1090ActionState(message)
      logActivity(`dump1090: ${message}`)
      await refreshDump1090Diagnostics()
    } catch (error) {
      const message = error instanceof Error ? error.message : 'dump1090 connect failed'
      setDump1090ActionState(message)
      logActivity(`dump1090 connect failed: ${message}`)
    }
  }

  async function disconnectDump1090() {
    setDump1090ActionState('Disconnecting\u2026')

    try {
      const response = await send('/api/imports/dump1090/disconnect')

      if (!response.ok) {
        throw new Error(`Disconnect failed with ${response.status}`)
      }

      const result = (await response.json()) as Dump1090ConnectionSnapshot
      setDump1090Status(result)
      setDump1090ActionState('Disconnected')
      logActivity('dump1090: disconnected')
    } catch (error) {
      const message = error instanceof Error ? error.message : 'dump1090 disconnect failed'
      setDump1090ActionState(message)
      logActivity(`dump1090 disconnect failed: ${message}`)
    }
  }

  async function refreshDump1090Diagnostics() {
    const data = await getJson<ImportDiagnostic[]>('/api/imports/dump1090/diagnostics')

    if (data !== null) {
      setDump1090Diagnostics(sortDiagnostics(data))
    }
  }

  async function refreshImports() {
    const imports = await getJson<ImportState[]>('/api/imports')

    if (imports !== null) {
      setCatalog((current) => ({ ...current, imports }))
    }
  }

  async function refreshImportDiagnostics() {
    const data = await getJson<ImportDiagnostic[]>('/api/imports/diagnostics')

    if (data !== null) {
      setImportDiagnostics(sortDiagnostics(data))
    }
  }

  async function refreshStreamMetrics() {
    const data = await getJson<StreamMetrics>('/api/streams/synthetic/metrics')

    if (data !== null) {
      setStreamMetrics(data)
    }
  }

  async function refreshAircraftTracks() {
    const data = await getJson<AircraftTrack[]>('/api/aircraft')

    if (data !== null) {
      setAircraftTracks(sortAircraftTracks(data))
    }
  }

  async function refreshRemoteIdObservations() {
    const data = await getJson<RemoteIdObservation[]>('/api/remote-id/observations?limit=100')

    if (data !== null) {
      setRemoteIdObservations(sortRemoteIdObservations(data))
    }
  }

  async function refreshSondeTracks() {
    const data = await getJson<SondeTrack[]>('/api/sondes')

    if (data !== null) {
      setSondeTracks(sortSondeTracks(data))
    }
  }

  async function refreshExternalProcesses() {
    const data = await getJson<ExternalDecoderProcess[]>('/api/external-decoders')

    if (data !== null) {
      setExternalProcesses(sortExternalProcesses(data))
    }
  }

  async function refreshExternalDiagnostics() {
    const data = await getJson<ExternalDecoderDiagnostic[]>('/api/external-decoders/diagnostics')

    if (data !== null) {
      setExternalDiagnostics(sortExternalDiagnostics(data))
    }
  }

  async function refreshWefaxState() {
    const data = await getJson<WefaxDecoderState>('/api/wefax/state')

    if (data !== null) {
      setWefaxState(data)
    }
  }

  async function refreshStorageSnapshot() {
    const data = await getJson<StorageSnapshot>('/api/storage')

    if (data !== null) {
      setStorageSnapshot(data)
    }

    await refreshOperatorDiagnostics()
  }

  async function refreshOperatorDiagnostics() {
    const data = await getJson<OperatorDiagnostics>('/api/diagnostics/operator')

    if (data !== null) {
      setOperatorDiagnostics(data)
    }
  }

  async function refreshHardwareSources() {
    const data = await getJson<HardwareSource[]>('/api/hardware-sources')

    if (data !== null) {
      setHardwareSources(sortHardwareSources(data))
    }
  }

  async function refreshHardwareDiagnostics() {
    const data = await getJson<HardwareSourceDiagnostic[]>('/api/hardware-sources/diagnostics')

    if (data !== null) {
      setHardwareDiagnostics(sortHardwareDiagnostics(data))
    }
  }

  async function startHardwareSource(source: HardwareSource) {
    setHardwareActionState(`Starting ${source.name}`)

    const sampleRateHz = source.id === 'rtl-tcp-local' ? 1024000 : 48000
    const bandwidthHz = source.id === 'rtl-tcp-local' ? 200000 : 24000
    const frequencyMHz = source.id === 'rtl-tcp-local' ? 136.8 : 136.8

    try {
      const response = await send('/api/hardware-sources/start', {
        sourceId: source.id,
        decoderId: source.id === 'rtl-tcp-local' ? 'wideband-rf-monitor' : 'file-audio-acars',
        sampleRateHz,
        bandwidthHz,
        frequencyMHz,
        requiresExclusiveOwnership: true,
      })

      if (!response.ok) {
        throw new Error(`Source start failed with ${response.status}`)
      }

      const updated = (await response.json()) as HardwareSource
      setHardwareActionState(`${updated.name}: ${updated.state}`)
      await refreshHardwareSources()
      await refreshHardwareDiagnostics()
    } catch (error) {
      setHardwareActionState(error instanceof Error ? error.message : 'Source start failed')
    }
  }

  async function stopHardwareSource(sourceId: string) {
    setHardwareActionState(`Stopping ${sourceId}`)

    try {
      const response = await send(apiPath`/api/hardware-sources/${sourceId}/stop`)

      if (!response.ok) {
        throw new Error(`Source stop failed with ${response.status}`)
      }

      const updated = (await response.json()) as HardwareSource
      setHardwareActionState(`${updated.name}: ${updated.state}`)
      await refreshHardwareSources()
      await refreshHardwareDiagnostics()
    } catch (error) {
      setHardwareActionState(error instanceof Error ? error.message : 'Source stop failed')
    }
  }

  async function simulateHardwareSource(sourceId: string, scenario: string) {
    if (scenario === 'failure' && !window.confirm(`Simulate a failure for ${sourceId}? This will mark the source degraded/offline.`)) {
      return
    }

    setHardwareActionState(`${sourceId}: ${scenario}`)

    try {
      const response = await send(apiPath`/api/hardware-sources/${sourceId}/simulate/${scenario}`)

      if (!response.ok) {
        throw new Error(`Source simulation failed with ${response.status}`)
      }

      const result = (await response.json()) as { sourceId: string; scenario: string; state: SourceState }
      const message = `${result.sourceId}: ${result.state} after ${result.scenario}`
      setHardwareActionState(message)
      logActivity(`hardware source ${message}`)
      await refreshHardwareSources()
      await refreshHardwareDiagnostics()
    } catch (error) {
      const message = error instanceof Error ? error.message : 'Source simulation failed'
      setHardwareActionState(message)
      logActivity(`hardware source simulation failed: ${message}`)
    }
  }

  async function exportStorageSnapshot() {
    setStorageActionState('Exporting snapshot')

    try {
      const response = await send('/api/storage/export?exportName=manual-snapshot')

      if (!response.ok) {
        throw new Error(`Storage export failed with ${response.status}`)
      }

      const result = (await response.json()) as { messagesExported: number; tracksExported: number; diagnosticsExported: number }
      recordStorageAction(`${result.messagesExported} messages / ${result.tracksExported} tracks / ${result.diagnosticsExported} diagnostics exported`)
      await refreshStorageSnapshot()
    } catch (error) {
      setStorageActionState(error instanceof Error ? error.message : 'Storage export failed')
    }
  }

  async function applyStorageRetention() {
    if (!window.confirm('Apply retention now? This permanently deletes messages, tracks, and diagnostics older than the configured window.')) {
      return
    }

    setStorageActionState('Applying retention')

    try {
      const response = await send('/api/storage/retention/apply?messageDays=30&trackDays=30&diagnosticDays=14')

      if (!response.ok) {
        throw new Error(`Retention failed with ${response.status}`)
      }

      const result = (await response.json()) as { messagesRemoved: number; tracksRemoved: number; diagnosticsRemoved: number }
      recordStorageAction(`${result.messagesRemoved} messages / ${result.tracksRemoved} tracks / ${result.diagnosticsRemoved} diagnostics removed`)
      await refreshStorageSnapshot()
    } catch (error) {
      setStorageActionState(error instanceof Error ? error.message : 'Retention failed')
    }
  }

  function recordStorageAction(message: string) {
    setStorageActionState(message)
    setStorageHistory((current) => [message, ...current].slice(0, 4))
    logActivity(`storage: ${message}`)
  }

  return (
    <main className="shell">
      <aside className="sidebar" aria-label="AeroHub sections">
        <div className="brand">
          <span className="brand-mark">AH</span>
          <div>
            <strong>AeroHub</strong>
            <span>Aviation SDR console</span>
          </div>
        </div>

        <nav>
          <a href="#live-rf">Live RF</a>
          <a href="#messages">Messages</a>
          <a href="#map">Map</a>
          <a href="#aircraft">Aircraft</a>
          <a href="#decoders">Decoders</a>
          <a href="#imports">Imports</a>
          <a href="#wefax">WEFAX</a>
          <a href="#settings">Settings</a>
        </nav>

        <ActivityLog entries={activityLog} />
      </aside>

      <section className="workspace">
        <header className="topbar">
          <div>
            <p className="eyebrow">Sprint 11 hardware sources</p>
            <h1>Live input adapters, ownership, and source health</h1>
          </div>
          <div className="topbar-status">
            <BackendStatus health={health} />
            <HubStatusBadge state={hubState} />
          </div>
        </header>

        <article className="panel map-panel" id="map" aria-label="Live aircraft map">
          <div className="panel-heading">
            <h2>Map</h2>
            <span>
              {mapTracks.filter((track) => track.latitude != null && track.longitude != null).length} positioned / {mapTracks.length} tracks
            </span>
          </div>
          <div className="map-toggles">
            <label className="flight-track-toggle">
              <input type="checkbox" checked={showFlightTrack} onChange={(event) => setShowFlightTrack(event.target.checked)} />
              Show flight track for selected aircraft
            </label>
            <label className="flight-track-toggle">
              <input type="checkbox" checked={showRangeRings} onChange={(event) => setShowRangeRings(event.target.checked)} />
              Show range rings (50 mi intervals)
            </label>
            <label className="flight-track-toggle">
              <input type="checkbox" checked={showNavaids} onChange={(event) => setShowNavaids(event.target.checked)} />
              Show radio navaids ({navaids.length})
            </label>
            <label className="flight-track-toggle">
              <input type="checkbox" checked={showClustering} onChange={(event) => setShowClustering(event.target.checked)} />
              Cluster markers when zoomed out
            </label>
            <label className="flight-track-toggle">
              <input type="checkbox" checked={showLastHourOnly} onChange={(event) => setShowLastHourOnly(event.target.checked)} />
              Only show last hour of traffic
            </label>
            <label className="flight-track-toggle">
              <input type="checkbox" checked={followSelectedAircraft} onChange={(event) => setFollowSelectedAircraft(event.target.checked)} />
              Follow selected aircraft
            </label>
            <label className="flight-track-toggle">
              <input type="checkbox" checked={positionOnlyFilter} onChange={(event) => setPositionOnlyFilter(event.target.checked)} />
              Position only
            </label>
          </div>
          <div className="map-filters">
            <div className="map-class-filters" aria-label="Filter by aircraft class">
              {ALL_AIRCRAFT_CLASSES.map((aircraftClass) => (
                <label key={aircraftClass} className="map-class-filter-toggle">
                  <input
                    type="checkbox"
                    checked={classFilter.includes(aircraftClass)}
                    onChange={() => toggleClassFilter(aircraftClass)}
                  />
                  <span className="aircraft-class-dot" style={{ backgroundColor: AIRCRAFT_CLASS_COLORS[aircraftClass] }} />
                  {aircraftClass}
                </label>
              ))}
            </div>
            <label className="map-altitude-filter">
              Alt min (ft)
              <input type="number" value={minAltitudeFilter} onChange={(event) => setMinAltitudeFilter(event.target.value)} placeholder="0" />
            </label>
            <label className="map-altitude-filter">
              Alt max (ft)
              <input type="number" value={maxAltitudeFilter} onChange={(event) => setMaxAltitudeFilter(event.target.value)} placeholder="45000" />
            </label>
            <button className="action compact-action" type="button" onClick={() => exportTracksAsCsv(mapTracks)}>
              Export (CSV)
            </button>
            <button className="action compact-action" type="button" onClick={() => exportTracksAsGeoJson(mapTracks)}>
              Export (GeoJSON)
            </button>
          </div>
          <div className="map-panel-body">
            <AircraftMap
              tracks={mapTracks}
              sondes={sondeTracks}
              navaids={navaids}
              selectedAircraftId={selectedAircraftId}
              onSelectAircraft={setSelectedAircraftId}
              showFlightTrack={showFlightTrack}
              showRangeRings={showRangeRings}
              showNavaids={showNavaids}
              showClustering={showClustering}
              followSelectedAircraft={followSelectedAircraft}
            />
            <AircraftListPanel tracks={mapTracks} selectedAircraftId={selectedAircraftId} onSelectAircraft={setSelectedAircraftId} />
          </div>
        </article>

        <section className="grid" aria-label="AeroHub overview">
          <article className="panel spectrum" id="live-rf">
            <div className="panel-heading">
              <h2>Live RF</h2>
              <span>{streamMetrics?.state ?? 'Offline'}</span>
            </div>
            <div className="stream-actions" aria-label="Synthetic RF replay controls">
              {[1, 5, 20].map((speedMultiplier) => (
                <button key={speedMultiplier} className="action compact-action" type="button" onClick={() => replaySyntheticStream(speedMultiplier)}>
                  Replay {speedMultiplier}x
                </button>
              ))}
            </div>
            <p className="panel-copy status-line">{streamState}</p>
            <SpectrumCanvas stream={rfStream} />
            <WaterfallCanvas stream={rfStream} />
            <HardwareSourcePanel
              sources={hardwareSources}
              diagnostics={hardwareDiagnostics}
              actionState={hardwareActionState}
              onStart={startHardwareSource}
              onStop={stopHardwareSource}
              onSimulate={simulateHardwareSource}
            />
            <FeederPanel
              feeders={feeders}
              diagnostics={feederDiagnostics}
              actionState={feederActionState}
              onStart={startFeeder}
              onStop={stopFeeder}
              onTest={sendFeederTest}
            />
          </article>

          <article className="panel" id="messages">
            <div className="panel-heading">
              <h2>Messages</h2>
              <span>{filteredMessages.length} shown / {messages.length} recent</span>
            </div>
            <button className="action" type="button" onClick={replayAcarsFixture}>
              Replay ACARS Fixture
            </button>
            <p className="panel-copy status-line">{replayState}</p>
            <label className="filter">
              <span>Filter</span>
              <select value={messageFilter} onChange={(event) => setMessageFilter(event.target.value)}>
                <option value="all">All Messages</option>
                <option value="Confirmed">Confirmed</option>
                <option value="Candidate">Candidate</option>
                <option value="Observed">Observed</option>
                <option value="Unknown">Unknown</option>
                <option value="warnings">Warnings</option>
              </select>
            </label>
            <MessageList messages={filteredMessages} selectedMessageId={selectedMessage?.id} onSelect={setSelectedMessageId} isLoading={isInitialLoad} />
          </article>

          <article className="panel" id="aircraft">
            <div className="panel-heading">
              <h2>Aircraft</h2>
              <span>{aircraftTracks.length} tracks</span>
            </div>
            <dl className="metrics">
              <div>
                <dt>Sources</dt>
                <dd>{catalog.sources.length}</dd>
              </div>
              <div>
                <dt>Decoders</dt>
                <dd>{operatorDiagnostics?.activeDecoders ?? catalog.decoders.length}</dd>
              </div>
              <div>
                <dt>Imports</dt>
                <dd>{operatorDiagnostics?.activeImports ?? catalog.imports.length}</dd>
              </div>
              <div>
                <dt>Spectrum frames</dt>
                <dd>{streamMetrics?.spectrumFramesProduced ?? 0}</dd>
              </div>
              <div>
                <dt>Waterfall rows</dt>
                <dd>{streamMetrics?.waterfallRowsProduced ?? 0}</dd>
              </div>
              <div>
                <dt>Queue depth</dt>
                <dd>{operatorDiagnostics?.streamQueueDepth ?? streamMetrics?.queueDepth ?? 0}</dd>
              </div>
              <div>
                <dt>Warnings</dt>
                <dd>{operatorDiagnostics?.activeWarnings ?? importDiagnostics.length}</dd>
              </div>
              <div>
                <dt>Aircraft tracks</dt>
                <dd>{aircraftTracks.length}</dd>
              </div>
              <div>
                <dt>External processes</dt>
                <dd>{externalProcesses.length}</dd>
              </div>
              <div>
                <dt>Stored messages</dt>
                <dd>{storageSnapshot?.messageCount ?? 0}</dd>
              </div>
              <div>
                <dt>Stored tracks</dt>
                <dd>{storageSnapshot?.aircraftTrackCount ?? 0}</dd>
              </div>
              <div>
                <dt>Cached positions</dt>
                <dd>{storageSnapshot?.positionSampleCount ?? 0}</dd>
              </div>
              <div>
                <dt>Storage bytes</dt>
                <dd>{formatBytes(operatorDiagnostics?.storageBytesUsed ?? storageSnapshot?.bytesUsed ?? 0)}</dd>
              </div>
            </dl>
            <div className="storage-actions" aria-label="Storage actions">
              <button className="action compact-action" type="button" onClick={refreshStorageSnapshot}>
                Refresh Storage
              </button>
              <button className="action compact-action" type="button" onClick={exportStorageSnapshot}>
                Export Snapshot
              </button>
              <button className="action compact-action" type="button" onClick={applyStorageRetention}>
                Apply Retention
              </button>
            </div>
            <p className="panel-copy status-line">{storageActionState}</p>
            {operatorDiagnostics ? (
              <div className="panel-copy" aria-label="Operator health summary">
                <strong>{operatorDiagnostics.systemHealth}</strong>
                <span> / {operatorDiagnostics.environment} / {operatorDiagnostics.version}</span>
                {operatorDiagnostics.recentWarnings.length > 0 ? (
                  <ul className="status-list">
                    {operatorDiagnostics.recentWarnings.map((warning) => <li key={warning}>{warning}</li>)}
                  </ul>
                ) : null}
              </div>
            ) : null}
            <StorageHistory entries={storageHistory} />
            <Dump1090Panel
              status={dump1090Status}
              diagnostics={dump1090Diagnostics}
              form={dump1090Form}
              actionState={dump1090ActionState}
              onFormChange={setDump1090Form}
              onConnect={connectDump1090}
              onDisconnect={disconnectDump1090}
            />
            <p className="panel-copy status-line">
              See the full-screen <a href="#map">Map</a> section for live aircraft positions.
            </p>
            <AircraftTrackTable tracks={aircraftTracks} isLoading={isInitialLoad} />
          </article>

          <article className="panel" id="decoders">
            <div className="panel-heading">
              <h2>Message Detail</h2>
              <span>{selectedMessage?.acars?.label ?? selectedMessage?.kind ?? 'No message selected'}</span>
            </div>
            <MessageDetail message={selectedMessage} />
          </article>

          <article className="panel" id="imports">
            <div className="panel-heading">
              <h2>Imports</h2>
              <span>{importDiagnostics.length} diagnostics</span>
            </div>
            <p className="panel-copy">
              Native decoder output and imported app output will share the same normalized message and aircraft-track pipeline.
            </p>
            <button className="action secondary" type="button" onClick={startNdjsonImport}>
              Start NDJSON Import
            </button>
            <p className="panel-copy status-line">{importState}</p>
            <button className="action secondary" type="button" onClick={startAdsbImport}>
              Start ADS-B Import
            </button>
            <p className="panel-copy status-line">{adsbImportState}</p>
            <button className="action secondary" type="button" onClick={startSatcomImport}>
              Start SATCOM Import
            </button>
            <p className="panel-copy status-line">{satcomImportState}</p>
            <button className="action secondary" type="button" onClick={startRadiosondeImport}>
              Start RadioSonde Import
            </button>
            <p className="panel-copy status-line">{radiosondeImportState}</p>
            <div className="split-actions">
              <button className="action secondary" type="button" onClick={() => startExternalImport('sample-dumphfdl-json', 'dumphfdl')}>
                Import dumphfdl
              </button>
              <button className="action secondary" type="button" onClick={() => startExternalImport('sample-dumpvdl2-json', 'dumpvdl2')}>
                Import dumpvdl2
              </button>
            </div>
            <p className="panel-copy status-line">{externalImportState}</p>
            <ul className="status-list">
              {catalog.imports.map((importSource) => (
                <li key={importSource.id}>
                  <strong>{importSource.name}</strong>
                  <span>{importSource.sourceFormat} / {importSource.state}</span>
                  <span>{importSource.acceptedRecords} accepted / {importSource.rejectedRecords} quarantined</span>
                  {importSource.lastError ? <span>{importSource.lastError}</span> : null}
                </li>
              ))}
            </ul>
            <ImportDiagnostics diagnostics={importDiagnostics} />
            <ExternalDecoderPanel processes={externalProcesses} diagnostics={externalDiagnostics} stateText={externalProcessState} onSimulate={simulateExternalProcess} />
          </article>

          <RadioSondePanel sondes={sondeTracks} actionState={radiosondeImportState} onStartImport={startRadiosondeImport} />

          <CommercialDronePanel tracks={aircraftTracks} observations={remoteIdObservations} actionState={remoteIdImportState} onStartImport={startRemoteIdImport} />

          <article className="panel wefax-panel" id="wefax">
            <div className="panel-heading">
              <h2>WEFAX</h2>
              <span>{wefaxState?.syncState ?? 'Searching'}</span>
            </div>
            <div className="stream-actions" aria-label="WEFAX replay controls">
              <button className="action compact-action" type="button" onClick={() => replayWefax(false)}>
                Replay WEFAX
              </button>
              <button className="action compact-action" type="button" onClick={() => replayWefax(true)}>
                Replay Partial
              </button>
            </div>
            <p className="panel-copy status-line">{wefaxReplayState}</p>
            <div className="wefax-controls">
              <label>
                <input type="checkbox" checked={wefaxInverted} onChange={(event) => updateWefaxControls(event.target.checked, wefaxSlant)} />
                Invert
              </label>
              <label>
                Slant
                <input type="range" min="-3" max="3" step="0.5" value={wefaxSlant} onChange={(event) => updateWefaxControls(wefaxInverted, Number(event.target.value))} />
              </label>
              <button className="action compact-action" type="button" onClick={() => updateWefaxControls(false, 0)}>
                Resync
              </button>
            </div>
            <WefaxCanvas lines={wefaxLines} />
            <WefaxStatus state={wefaxState} />
          </article>

          <DecoderSettingsPanel settings={decoderSettings} actionState={settingsActionState} onSave={updateDecoderSettings} />
        </section>
      </section>
    </main>
  )
}

export default App
