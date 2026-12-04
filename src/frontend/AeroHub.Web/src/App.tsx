import { HubConnectionState } from '@microsoft/signalr'
import { useEffect, useState } from 'react'
import { AircraftPanel } from './features/aircraft/AircraftPanel.tsx'
import { DroneSection } from './features/drones/DroneSection.tsx'
import { ImportsPanel } from './features/imports/ImportsPanel.tsx'
import { MapPanel } from './features/map/MapPanel.tsx'
import { MessageDetailPanel } from './features/messages/MessageDetailPanel.tsx'
import { MessagesPanel } from './features/messages/MessagesPanel.tsx'
import { LiveRfPanel } from './features/rf/LiveRfPanel.tsx'
import { DecoderSettingsSection } from './features/settings/DecoderSettingsSection.tsx'
import { RadioSondeSection } from './features/sondes/RadioSondeSection.tsx'
import { ActivityLog } from './features/status/ActivityLog.tsx'
import { BackendStatus } from './features/status/BackendStatus.tsx'
import { HubStatusBadge } from './features/status/HubStatusBadge.tsx'
import { WefaxPanel } from './features/wefax/WefaxPanel.tsx'
import { connectHub } from './realtime/hubClient.ts'
import { createLiveStores } from './realtime/liveStores.ts'
import { LiveStoresContext } from './realtime/LiveStoresContext.ts'
import { loadStartupState } from './realtime/loadStartupState.ts'
import { useStore } from './realtime/store.ts'
import { startTrackExpiry } from './realtime/trackExpiry.ts'
import type { HealthState } from './types.ts'

/** Connect the hub after this long even if the startup load hasn't finished. */
const STARTUP_HUB_FALLBACK_MS = 10_000

/**
 * The console shell: loads the initial state, keeps the hub connected, and lays out the
 * panels. Each panel subscribes to the stores it shows and owns its own actions.
 */
function App() {
  const [live] = useState(createLiveStores)
  const [health, setHealth] = useState<HealthState>({ status: 'checking' })
  const [hubState, setHubState] = useState<HubConnectionState>(HubConnectionState.Disconnected)
  // The hub connects once the startup load has settled, so its snapshots (and any event
  // after them) always land after the HTTP results and are never overwritten by older data.
  const [startupSettled, setStartupSettled] = useState(false)
  // The list and the detail panel live in different grid cells but share these.
  const [messageFilter, setMessageFilter] = useState('all')
  const [selectedMessageId, setSelectedMessageId] = useState<string | null>(null)
  const messageView = { filter: messageFilter, selectedMessageId }
  const activity = useStore(live.activity)

  useEffect(() => {
    const controller = new AbortController()
    // A slow endpoint mustn't hold up live updates (and alerts) for long.
    const startupFallback = setTimeout(() => setStartupSettled(true), STARTUP_HUB_FALLBACK_MS)

    loadStartupState(live, controller.signal)
      .then((data) => setHealth({ status: 'online', data }))
      .catch((error: unknown) => {
        if (!controller.signal.aborted) {
          setHealth({ status: 'offline', message: error instanceof Error ? error.message : 'Backend is offline' })
        }
      })
      .finally(() => {
        if (!controller.signal.aborted) {
          live.isInitialLoad.set(false)
          setStartupSettled(true)
        }
      })

    return () => {
      clearTimeout(startupFallback)
      controller.abort()
    }
  }, [live])

  useEffect(() => (startupSettled ? connectHub(live, { onStateChange: setHubState }) : undefined), [live, startupSettled])

  // The backend was down when the page loaded, and the hub has just reached it: load what the
  // hub has no snapshot for (navaids, sources, storage, operator diagnostics) and the health.
  const isOffline = health.status === 'offline'
  useEffect(() => {
    if (!isOffline || hubState !== HubConnectionState.Connected) {
      return undefined
    }

    const controller = new AbortController()
    loadStartupState(live, controller.signal)
      .then((data) => setHealth({ status: 'online', data }))
      .catch(() => {
        // Still offline; the next reconnect tries again.
      })

    return () => controller.abort()
  }, [live, isOffline, hubState])
  useEffect(() => startTrackExpiry(live), [live])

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

          <ActivityLog entries={activity} />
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

          <MapPanel />

          <section className="grid" aria-label="AeroHub overview">
            <LiveRfPanel />
            <MessagesPanel view={messageView} onFilterChange={setMessageFilter} onSelect={setSelectedMessageId} />
            <AircraftPanel />
            <MessageDetailPanel view={messageView} />
            <ImportsPanel />
            <RadioSondeSection />
            <DroneSection />
            <WefaxPanel />
            <DecoderSettingsSection />
          </section>
        </section>
      </main>
    </LiveStoresContext.Provider>
  )
}

export default App
