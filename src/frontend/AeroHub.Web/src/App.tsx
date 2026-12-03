import { HubConnectionState } from '@microsoft/signalr'
import { useEffect, useState } from 'react'
import { apiPath, getJson, requireJson, send } from './api/http.ts'
import { connectHub } from './realtime/hubClient.ts'
import { createLiveStores } from './realtime/liveStores.ts'
import { LiveStoresContext } from './realtime/LiveStoresContext.ts'
import { StoreValue } from './realtime/StoreValue.tsx'
import { useStore } from './realtime/store.ts'
import { MapPanel } from './features/map/MapPanel.tsx'
import { AircraftTrackTable } from './features/aircraft/AircraftTrackTable.tsx'
import { sortAircraftTracks, sortRemoteIdObservations } from './features/aircraft/tracks.ts'
import { CommercialDronePanel } from './features/drones/CommercialDronePanel.tsx'
import { FeederPanel } from './features/feeders/FeederPanel.tsx'
import { sortFeederDiagnostics } from './features/feeders/sorting.ts'
import { HardwareSourcePanel } from './features/hardware/HardwareSourcePanel.tsx'
import { sortHardwareDiagnostics, sortHardwareSources } from './features/hardware/sorting.ts'
import { Dump1090Panel } from './features/imports/Dump1090Panel.tsx'
import { ExternalDecoderPanel } from './features/imports/ExternalDecoderPanel.tsx'
import { ImportDiagnostics } from './features/imports/ImportDiagnostics.tsx'
import { sortDiagnostics, sortExternalDiagnostics, sortExternalProcesses } from './features/imports/sorting.ts'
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
import type { AircraftTrack, DecoderSettings, DecoderState, Dump1090ConnectionSnapshot, Dump1090FormState, ExternalDecoderDiagnostic, ExternalDecoderProcess, FeederDiagnostic, FeederStatus, HardwareSource, HardwareSourceDiagnostic, HealthState, HealthStatus, ImportDiagnostic, ImportState, Navaid, NormalizedAviationMessage, OperatorDiagnostics, RemoteIdObservation, RuntimeSource, SondeTrack, SourceState, StorageSnapshot, StreamMetrics, WefaxDecoderState, WefaxSyncState } from './types.ts'
import 'leaflet/dist/leaflet.css'
import './App.css'

function App() {
  // Everything the hub pushes lives in external stores. App keeps only the setters for the
  // fast feeds; the panels that show them subscribe themselves, so a track batch or a
  // spectrum frame no longer re-renders the whole console.
  const [live] = useState(createLiveStores)
  const [health, setHealth] = useState<HealthState>({ status: 'checking' })
  const [operatorDiagnostics, setOperatorDiagnostics] = useState<OperatorDiagnostics | null>(null)
  const catalog = useStore(live.catalog)
  const setCatalog = live.catalog.set
  const importDiagnostics = useStore(live.importDiagnostics)
  const setImportDiagnostics = live.importDiagnostics.set
  const externalProcesses = useStore(live.externalProcesses)
  const setExternalProcesses = live.externalProcesses.set
  const externalDiagnostics = useStore(live.externalDiagnostics)
  const setExternalDiagnostics = live.externalDiagnostics.set
  const messages = useStore(live.messages)
  const setMessages = live.messages.set
  const setStreamMetrics = live.streamMetrics.set
  const setAircraftTracks = live.aircraftTracks.set
  const setRemoteIdObservations = live.remoteIdObservations.set
  const [remoteIdImportState, setRemoteIdImportState] = useState('Idle')
  const setSondeTracks = live.sondeTracks.set
  const [navaids, setNavaids] = useState<Navaid[]>([])
  const setWefaxState = live.wefaxState.set
  const setWefaxLines = live.wefaxLines.set
  const [wefaxReplayState, setWefaxReplayState] = useState('Idle')
  const [wefaxInverted, setWefaxInverted] = useState(false)
  const [wefaxSlant, setWefaxSlant] = useState(0)
  const [storageSnapshot, setStorageSnapshot] = useState<StorageSnapshot | null>(null)
  const [storageActionState, setStorageActionState] = useState('Idle')
  const [storageHistory, setStorageHistory] = useState<string[]>([])
  const hardwareSources = useStore(live.hardwareSources)
  const setHardwareSources = live.hardwareSources.set
  const hardwareDiagnostics = useStore(live.hardwareDiagnostics)
  const setHardwareDiagnostics = live.hardwareDiagnostics.set
  const [hardwareActionState, setHardwareActionState] = useState('Idle')
  const dump1090Status = useStore(live.dump1090Status)
  const setDump1090Status = live.dump1090Status.set
  const dump1090Diagnostics = useStore(live.dump1090Diagnostics)
  const setDump1090Diagnostics = live.dump1090Diagnostics.set
  const [dump1090Form, setDump1090Form] = useState<Dump1090FormState>({ host: '', port: 8080, jsonPath: '/data/aircraft.json', pollIntervalSeconds: 5 })
  const [dump1090ActionState, setDump1090ActionState] = useState('Idle')
  const feeders = useStore(live.feeders)
  const setFeeders = live.feeders.set
  const feederDiagnostics = useStore(live.feederDiagnostics)
  const setFeederDiagnostics = live.feederDiagnostics.set
  const [feederActionState, setFeederActionState] = useState('Idle')
  const decoderSettings = useStore(live.decoderSettings)
  const setDecoderSettings = live.decoderSettings.set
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



  function logActivity(message: string) {
    const timestamp = new Date().toLocaleTimeString()
    setActivityLog((current) => [`${timestamp} — ${message}`, ...current].slice(0, 8))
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
        live.catalog.set({
          sources: sourcesData ?? [],
          decoders: decodersData ?? [],
          imports: importsData ?? [],
        })
        live.importDiagnostics.set(diagnosticsData ?? [])
        live.messages.set(messagesData === null ? [] : sortMessages(messagesData))
        live.streamMetrics.set(streamMetricsData)
        live.aircraftTracks.set(aircraftData === null ? [] : sortAircraftTracks(aircraftData))
        live.remoteIdObservations.set(remoteIdObservationsData === null ? [] : sortRemoteIdObservations(remoteIdObservationsData))
        live.externalProcesses.set(externalData === null ? [] : sortExternalProcesses(externalData))
        live.externalDiagnostics.set(externalDiagnosticsData === null ? [] : sortExternalDiagnostics(externalDiagnosticsData))
        live.wefaxState.set(wefaxData)
        setStorageSnapshot(storageData)
        live.hardwareSources.set(hardwareSourcesData === null ? [] : sortHardwareSources(hardwareSourcesData))
        live.hardwareDiagnostics.set(hardwareDiagnosticsData === null ? [] : sortHardwareDiagnostics(hardwareDiagnosticsData))
        live.dump1090Status.set(dump1090StatusData)
        live.dump1090Diagnostics.set(dump1090DiagnosticsData === null ? [] : sortDiagnostics(dump1090DiagnosticsData))
        live.sondeTracks.set(sondesData === null ? [] : sortSondeTracks(sondesData))
        setNavaids(navaidsData ?? [])
        live.feeders.set(feedersData ?? [])
        live.feederDiagnostics.set(feederDiagnosticsData === null ? [] : sortFeederDiagnostics(feederDiagnosticsData))
        live.decoderSettings.set(settingsData)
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
  }, [live])

  useEffect(() => connectHub(live, {
    onStateChange: setHubState,
    onActivity: logActivity,
    onWefaxState: (state) => {
      setWefaxInverted(state.isInverted)
      setWefaxSlant(state.slantCorrection)
    },
  }), [live])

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
    <LiveStoresContext.Provider value={live}>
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

          <MapPanel navaids={navaids} />

          <section className="grid" aria-label="AeroHub overview">
            <article className="panel spectrum" id="live-rf">
              <div className="panel-heading">
                <h2>Live RF</h2>
                <span><StoreValue store={live.streamMetrics}>{(metrics) => metrics?.state ?? 'Offline'}</StoreValue></span>
              </div>
              <div className="stream-actions" aria-label="Synthetic RF replay controls">
                {[1, 5, 20].map((speedMultiplier) => (
                  <button key={speedMultiplier} className="action compact-action" type="button" onClick={() => replaySyntheticStream(speedMultiplier)}>
                    Replay {speedMultiplier}x
                  </button>
                ))}
              </div>
              <p className="panel-copy status-line">{streamState}</p>
              <SpectrumCanvas stream={live.rf} />
              <WaterfallCanvas stream={live.rf} />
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
                <span><StoreValue store={live.aircraftTracks}>{(tracks) => tracks.length}</StoreValue> tracks</span>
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
                  <dd><StoreValue store={live.streamMetrics}>{(metrics) => metrics?.spectrumFramesProduced ?? 0}</StoreValue></dd>
                </div>
                <div>
                  <dt>Waterfall rows</dt>
                  <dd><StoreValue store={live.streamMetrics}>{(metrics) => metrics?.waterfallRowsProduced ?? 0}</StoreValue></dd>
                </div>
                <div>
                  <dt>Queue depth</dt>
                  <dd><StoreValue store={live.streamMetrics}>{(metrics) => operatorDiagnostics?.streamQueueDepth ?? metrics?.queueDepth ?? 0}</StoreValue></dd>
                </div>
                <div>
                  <dt>Warnings</dt>
                  <dd>{operatorDiagnostics?.activeWarnings ?? importDiagnostics.length}</dd>
                </div>
                <div>
                  <dt>Aircraft tracks</dt>
                  <dd><StoreValue store={live.aircraftTracks}>{(tracks) => tracks.length}</StoreValue></dd>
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
              <StoreValue store={live.aircraftTracks}>{(tracks) => <AircraftTrackTable tracks={tracks} isLoading={isInitialLoad} />}</StoreValue>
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

            <StoreValue store={live.sondeTracks}>
              {(sondes) => <RadioSondePanel sondes={sondes} actionState={radiosondeImportState} onStartImport={startRadiosondeImport} />}
            </StoreValue>

            <StoreValue store={live.aircraftTracks}>
              {(tracks) => (
                <StoreValue store={live.remoteIdObservations}>
                  {(observations) => <CommercialDronePanel tracks={tracks} observations={observations} actionState={remoteIdImportState} onStartImport={startRemoteIdImport} />}
                </StoreValue>
              )}
            </StoreValue>

            <article className="panel wefax-panel" id="wefax">
              <div className="panel-heading">
                <h2>WEFAX</h2>
                <span><StoreValue store={live.wefaxState}>{(state) => state?.syncState ?? 'Searching'}</StoreValue></span>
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
              <StoreValue store={live.wefaxLines}>{(lines) => <WefaxCanvas lines={lines} />}</StoreValue>
              <StoreValue store={live.wefaxState}>{(state) => <WefaxStatus state={state} />}</StoreValue>
            </article>

            <DecoderSettingsPanel settings={decoderSettings} actionState={settingsActionState} onSave={updateDecoderSettings} />
          </section>
        </section>
      </main>
    </LiveStoresContext.Provider>
  )
}

export default App
