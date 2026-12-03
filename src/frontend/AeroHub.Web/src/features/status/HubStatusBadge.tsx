import { HubConnectionState } from '@microsoft/signalr'

export function HubStatusBadge({ state }: { state: HubConnectionState }) {
  const isConnected = state === HubConnectionState.Connected
  const isReconnecting = state === HubConnectionState.Reconnecting || state === HubConnectionState.Connecting
  const statusClass = isConnected ? 'online' : isReconnecting ? 'checking' : 'offline'
  const label = isConnected ? 'Live updates connected' : isReconnecting ? 'Reconnecting\u2026' : 'Live updates disconnected'

  return (
    <div className={`status ${statusClass}`} aria-live="polite" aria-label="Live update connection status">
      <span />
      <div>
        <strong>{label}</strong>
        <small>SignalR / {state}</small>
      </div>
    </div>
  )
}
