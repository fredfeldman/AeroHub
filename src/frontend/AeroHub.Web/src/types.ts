export type AircraftTrack = {
  aircraftIdentifier: string
  updatedAtUtc: string
  latitude?: number
  longitude?: number
  altitudeFeet?: number
  sourceId: string
  confidence: string
  callsign?: string
  groundSpeedKnots?: number
  trackDegrees?: number
  sourceType: string
  correlationGroupId: string
  isStale: boolean
  emitterCategory?: string
  aircraftType?: string
  registration?: string
  operatorName?: string
  isMilitary?: boolean
  remoteIdSerialNumber?: string
  remoteIdOperatorId?: string
  remoteIdOperationType?: string
  remoteIdOperationTypeSource?: string
  remoteIdUasIdType?: string
  remoteIdUaType?: string
  remoteIdOperatorIdType?: number
  remoteIdMessageType?: string
  remoteIdAltitudeGeodeticMeters?: number
  remoteIdHeightAboveGroundMeters?: number
  remoteIdAltitudeBarometricMeters?: number
  remoteIdAltitudeReference?: string
  remoteIdVerticalSpeedMetersPerSecond?: number
  remoteIdHorizontalAccuracyMeters?: number
  remoteIdVerticalAccuracyMeters?: number
  remoteIdSpeedAccuracyMetersPerSecond?: number
  remoteIdDirectionAccuracyDegrees?: number
  remoteIdBroadcastAtUtc?: string
  remoteIdRadio?: string
  remoteIdSourceMac?: string
  remoteIdChannel?: number
  remoteIdRssi?: number
  remoteIdReceiverId?: string
  /** Mode A code as four octal digits, e.g. "7700". */
  squawk?: string
  /** ADS-B emergency status as readsb reports it ("none", "general", "nordo"...). */
  emergency?: string
  provenance: {
    path: string
    sourceId: string
    sourceName: string
    sourceApp?: string
    sourceFormat?: string
    rawReference: string
  }
}

export type AircraftClass = 'Military' | 'Government' | 'Commercial' | 'Civilian' | 'Unknown'

export type AircraftPhotoInfo = {
  thumbnailUrl: string
  largeUrl?: string
  photographerName?: string
  sourceLink?: string
}

export type HealthStatus = {
  serviceName: string
  version: string
  environment: string
  startedAtUtc: string
  checkedAtUtc: string
  capabilities: string[]
}

export type HealthState =
  | { status: 'checking' }
  | { status: 'online'; data: HealthStatus }
  | { status: 'offline'; message: string }

export type OperatorDiagnostics = {
  serviceName: string
  version: string
  environment: string
  startedAtUtc: string
  checkedAtUtc: string
  activeDecoders: number
  activeImports: number
  streamQueueDepth: number
  activeWarnings: number
  systemHealth: string
  storageBytesUsed: number
  recentWarnings: string[]
}

export type SourceState = 'Offline' | 'Starting' | 'Online' | 'Degraded' | 'Failed'

export type RuntimeSource = {
  id: string
  name: string
  state: SourceState
  adapterName: string
  frequencyMHz?: number
  capabilities: string[]
}

export type DecoderState = {
  id: string
  name: string
  state: SourceState
  produces: string[]
  requiresExclusiveSource: boolean
}

export type ImportState = {
  id: string
  name: string
  state: SourceState
  sourceFormat: string
  acceptedRecords: number
  rejectedRecords: number
  lastError?: string
}

export type ImportDiagnostic = {
  id: string
  occurredAtUtc: string
  importId: string
  severity: string
  code: string
  message: string
  rawReference?: string
}

export type ExternalDecoderProcess = {
  id: string
  name: string
  state: SourceState
  executableName: string
  detectedVersion?: string
  restartCount: number
  restartLimit: number
  lastStartedAtUtc?: string
  lastStoppedAtUtc?: string
  lastError?: string
  /** True for decoders AeroHub launches itself (acarsdec, dumphfdl, dumpvdl2). */
  canLaunch?: boolean
  executablePath?: string
  arguments?: string
  /** The OS process ID while the decoder is running. */
  processId?: number
  linesRead?: number
  messagesPublished?: number
  framesWithoutMessages?: number
  lastOutputAtUtc?: string
}

export type ExternalDecoderDiagnostic = {
  id: string
  occurredAtUtc: string
  processId: string
  severity: string
  code: string
  message: string
}

export type NormalizedAviationMessage = {
  id: string
  sequence: number
  receivedAtUtc: string
  kind: string
  summary: string
  acars?: {
    label?: string
    sublabel?: string
    preamble?: string
    applicationCategory: string
    decodedText: string
    unconsumedText?: string
  }
  datalink?: {
    applicationType: string
    direction: string
    messageReference?: string
    acknowledgementState?: string
    category: string
    aircraftIdentifier?: string
    latitude?: number
    longitude?: number
    altitudeFeet?: number
    rawText: string
  }
  satcom?: {
    satellite?: string
    channel?: string
    bearer?: string
    groundEndpoint?: string
    reassemblyState: string
  }
  aircraftIdentifier?: string
  transport?: string
  frequencyMHz?: number
  confidence: string
  rawPayload: string
  warnings: Array<{
    code: string
    message: string
    severity: string
  }>
  provenance: {
    path: string
    sourceId: string
    sourceName: string
    sourceFormat?: string
    adapterName: string
    rawReference: string
  }
}

export type RuntimeCatalog = {
  sources: RuntimeSource[]
  decoders: DecoderState[]
  imports: ImportState[]
}

export type SpectrumFrame = {
  sourceId: string
  sequence: number
  generatedAtUtc: string
  centerFrequencyMHz: number
  spanKHz: number
  bins: number[]
}

export type WaterfallRow = {
  sequence: number
  generatedAtUtc: string
  intensities: number[]
}

export type WaterfallRows = {
  sourceId: string
  firstSequence: number
  generatedAtUtc: string
  width: number
  rows: WaterfallRow[]
}

export type StreamMetrics = {
  sourceId: string
  state: SourceState
  speedMultiplier: number
  spectrumFramesProduced: number
  waterfallRowsProduced: number
  droppedVisualizationFrames: number
  queueDepth: number
  slowClientCount: number
  lastGeneratedAtUtc?: string
}

export type RemoteIdObservation = {
  id: string
  uasId?: string
  uasIdType?: string
  uaType?: string
  operatorId?: string
  operatorIdType?: number
  operationType?: string
  operationTypeSource?: string
  messageType: string
  broadcastAtUtc?: string
  receivedAtUtc: string
  latitude?: number
  longitude?: number
  altitudeGeodeticMeters?: number
  heightAboveGroundMeters?: number
  altitudeBarometricMeters?: number
  altitudeReference?: string
  groundSpeedMetersPerSecond?: number
  headingDegrees?: number
  verticalSpeedMetersPerSecond?: number
  horizontalAccuracyMeters?: number
  verticalAccuracyMeters?: number
  speedAccuracyMetersPerSecond?: number
  directionAccuracyDegrees?: number
  operatorLatitude?: number
  operatorLongitude?: number
  areaCount?: number
  areaRadiusMeters?: number
  areaCeilingMeters?: number
  areaFloorMeters?: number
  selfIdText?: string
  authenticationStatus?: string
  authenticationVerifiedBySource?: boolean
  radio?: string
  rssi?: number
  channel?: number
  receiverId?: string
  sourceMac?: string
  validationStatus?: string
  validationWarnings: string[]
}

export type RemoteIdFeedStatus = {
  id: string
  state: SourceState
  baseUrl?: string
  snapshotPath: string
  eventsPath: string
  acceptedObservations: number
  rejectedObservations: number
  connectedAtUtc?: string
  lastEventAtUtc?: string
  lastError?: string
}

export type RemoteIdFeedDiagnostic = {
  id: string
  occurredAtUtc: string
  severity: string
  code: string
  message: string
  rawReference?: string
}

export type RemoteIdFeedForm = {
  baseUrl: string
  snapshotPath: string
  eventsPath: string
}

/** The StratoTrace radiosonde feed. */
export type SondeFeedStatus = {
  id: string
  state: SourceState
  baseUrl?: string
  acceptedFrames: number
  rejectedFrames: number
  connectedAtUtc?: string
  lastFrameAtUtc?: string
  lastError?: string
}

export type SondeFeedDiagnostic = RemoteIdFeedDiagnostic

export type SondeTrack = {
  serial: string
  updatedAtUtc: string
  latitude?: number
  longitude?: number
  altitudeMeters?: number
  sourceId: string
  confidence: string
  sondeType?: string
  ascentRateMetersPerSecond?: number
  temperatureCelsius?: number
  humidityPercent?: number
  pressureHpa?: number
  sourceType: string
  correlationGroupId: string
  isStale: boolean
  frameSequence?: number
  crcValid?: boolean
  burstKill?: boolean
  batteryVoltage?: number
  frequencyMHz?: number
  rssi?: number
  provenance: {
    path: string
    sourceId: string
    sourceName: string
    sourceApp?: string
    sourceFormat?: string
    rawReference: string
  }
}

export type FeederStatus = {
  id: string
  name: string
  targetService: string
  protocol: string
  mode: string
  state: SourceState
  host?: string
  port: number
  stationId?: string
  connectedClients: number
  framesSent: number
  bytesSent: number
  framesDropped: number
  lastSentAtUtc?: string
  lastError?: string
  /** False for feeders AeroHub can't run (Beast needs raw Mode S frames). */
  isAvailable?: boolean
  unavailableReason?: string
}

export type FeederDiagnostic = {
  id: string
  occurredAtUtc: string
  feederId: string
  severity: string
  code: string
  message: string
}

type WefaxSettings = {
  isInverted: boolean
  slantCorrection: number
  ioc: number
  lineRateRpm: number
}

type Dump1090Settings = {
  host?: string
  port: number
  jsonPath: string
  pollIntervalSeconds: number
  autoConnect: boolean
}

type FeederSetting = {
  feederId: string
  host: string
  port: number
  stationId: string
  autoStart: boolean
}

type HardwareSourceSetting = {
  sourceId: string
  frequencyMHz?: number
  sampleRateHz?: number
  gainDb?: number
  agcEnabled: boolean
}

type LocalFrequencyProfileSetting = {
  id: string
  name: string
  frequencyMHz: number
  tags: string[]
}

export type DecoderSettings = {
  wefax: WefaxSettings
  dump1090: Dump1090Settings
  feeders: FeederSetting[]
  hardwareSources: HardwareSourceSetting[]
  frequencyProfiles: LocalFrequencyProfileSetting[]
  staleTrackTimeoutMinutes: number
  minimumConfidenceFilter: string
}

type NavaidType =
  | 'Vor'
  | 'Dvor'
  | 'Vortac'
  | 'VorDme'
  | 'IlsLocalizer'
  | 'IlsGlideslope'
  | 'MarkerBeacon'
  | 'Ndb'
  | 'Dme'

export type Navaid = {
  identifier: string
  name: string
  type: NavaidType
  latitude: number
  longitude: number
  elevationFeet?: number
  frequencyMHz: number
  associatedAirport?: string
  distanceMilesFromCenter: number
  bearingDegreesFromCenter: number
  usageNotes?: string
}

export type WefaxSyncState = 'Searching' | 'Locked' | 'Corrected' | 'Coasting' | 'Lost'

export type WefaxDecoderState = {
  sourceId: string
  state: SourceState
  syncState: WefaxSyncState
  ioc: number
  lineRateRpm: number
  isInverted: boolean
  slantCorrection: number
  imageWidth: number
  linesReceived: number
  lastLineAtUtc?: string
  warnings: Array<{
    code: string
    message: string
    severity: string
  }>
}

export type WefaxImageLine = {
  sourceId: string
  sequence: number
  generatedAtUtc: string
  lineNumber: number
  width: number
  syncState: WefaxSyncState
  confidence: number
  pixels: number[]
  toneMetrics: {
    startToneLevel: number
    stopToneLevel: number
    measuredAtUtc: string
  }
}

export type WefaxLineBatch = {
  sourceId: string
  firstSequence: number
  generatedAtUtc: string
  lines: WefaxImageLine[]
  state: WefaxDecoderState
}

export type StorageSnapshot = {
  rootPath: string
  messageCount: number
  aircraftTrackCount: number
  importDiagnosticCount: number
  bytesUsed: number
  checkedAtUtc: string
  positionSampleCount?: number
  remoteIdObservationCount?: number
}

export type HardwareSource = {
  id: string
  name: string
  state: SourceState
  adapterName: string
  inputKind: string
  ownerDecoderId?: string
  capabilities: {
    minimumSampleRateHz: number
    maximumSampleRateHz: number
    maximumBandwidthHz: number
    minimumFrequencyMHz: number
    maximumFrequencyMHz: number
    gainControls: string[]
    requiresExclusiveOwnership: boolean
    streamFraming: string
    acknowledgesTuneCommands: boolean
  }
  metrics: {
    sourceId: string
    state: SourceState
    configuredSampleRateHz: number
    configuredBandwidthHz: number
    tunedFrequencyMHz?: number
    buffersReceived: number
    droppedBuffers: number
    reconnectCount: number
    signalLevelDbfs?: number
    snrDb?: number
    queueDepth: number
    isClipping: boolean
    lastBufferAtUtc?: string
  }
  lastError?: string
  /** rtl_tcp: the host:port it connects to. */
  endpoint?: string
  /** rtl_tcp: what the server reported, e.g. "R820T, 29 gain steps". */
  deviceInfo?: string
  /** rtl_tcp gain last asked for, in dB; absent means automatic gain. */
  gainDb?: number
}

/** Connection and tuning options for an rtl_tcp start. */
export type RtlTcpOptions = {
  host: string
  port: number
  frequencyMHz: number
  sampleRateHz: number
  /** Manual gain in dB; undefined means the tuner's automatic gain. */
  gainDb?: number
}

export type HardwareSourceDiagnostic = {
  id: string
  occurredAtUtc: string
  sourceId: string
  severity: string
  code: string
  message: string
}

export type Dump1090ConnectionSnapshot = {
  importId: string
  state: SourceState
  host?: string
  port?: number
  jsonPath?: string
  pollIntervalSeconds: number
  acceptedRecords: number
  rejectedRecords: number
  lastPolledAtUtc?: string
  lastError?: string
}

export type Dump1090FormState = {
  host: string
  port: number
  jsonPath: string
  pollIntervalSeconds: number
}

/** An aircraft squawking 7500/7600/7700 or reporting an ADS-B emergency status. */
export type AircraftAlert = {
  id: string
  aircraftIdentifier: string
  kind: string
  severity: 'Critical' | 'Warning'
  description: string
  squawk?: string
  emergency?: string
  callsign?: string
  registration?: string
  latitude?: number
  longitude?: number
  altitudeFeet?: number
  raisedAtUtc: string
  lastSeenAtUtc: string
  clearedAtUtc?: string
  /** "reported-normal", "not-heard" or "superseded". */
  clearedReason?: string
  isActive: boolean
}
