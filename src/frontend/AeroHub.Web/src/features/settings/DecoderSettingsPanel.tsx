import { useEffect, useState } from 'react'
import type { DecoderSettings } from '../../types.ts'
import './settings.css'

export function DecoderSettingsPanel({
  settings,
  actionState,
  onSave,
}: {
  settings: DecoderSettings | null
  actionState: string
  onSave: (settings: DecoderSettings) => void
}) {
  const [draft, setDraft] = useState<DecoderSettings | null>(settings)

  useEffect(() => {
    setDraft(settings)
  }, [settings])

  if (!draft) {
    return (
      <article className="panel settings-panel" id="settings">
        <div className="panel-heading">
          <h2>Decoder Settings</h2>
          <span>Loading preferences&hellip;</span>
        </div>
      </article>
    )
  }

  return (
    <article className="panel settings-panel" id="settings">
      <div className="panel-heading">
        <h2>Decoder Settings</h2>
        <span>Persisted preferences</span>
      </div>
      <p className="panel-copy">
        Decoder thresholds, WEFAX parameters, dump1090 auto-connect, and data feeder auto-start preferences are persisted to disk in <code>data/store/settings.json</code> with automatic backup and crash recovery.
      </p>
      <div className="settings-grid">
        <div className="settings-section">
          <h3>General & Track Settings</h3>
          <label className="settings-field">
            Stale Track Expiry (minutes)
            <input
              type="number"
              min="1"
              max="120"
              value={draft.staleTrackTimeoutMinutes}
              onChange={(e) => setDraft({ ...draft, staleTrackTimeoutMinutes: Number(e.target.value) })}
            />
          </label>
        </div>

        <div className="settings-section">
          <h3>WEFAX Decoder Defaults</h3>
          <label className="settings-field">
            Default IOC
            <input
              type="number"
              value={draft.wefax.ioc}
              onChange={(e) => setDraft({ ...draft, wefax: { ...draft.wefax, ioc: Number(e.target.value) } })}
            />
          </label>
          <label className="settings-field">
            Line Rate (RPM)
            <input
              type="number"
              value={draft.wefax.lineRateRpm}
              onChange={(e) => setDraft({ ...draft, wefax: { ...draft.wefax, lineRateRpm: Number(e.target.value) } })}
            />
          </label>
        </div>

        <div className="settings-section">
          <h3>dump1090 Network Options</h3>
          <label className="settings-field">
            Default Host
            <input
              type="text"
              value={draft.dump1090.host ?? ''}
              onChange={(e) => setDraft({ ...draft, dump1090: { ...draft.dump1090, host: e.target.value } })}
              placeholder="e.g. 192.168.50.23"
            />
          </label>
          <label className="settings-field checkbox-field">
            <input
              type="checkbox"
              checked={draft.dump1090.autoConnect}
              onChange={(e) => setDraft({ ...draft, dump1090: { ...draft.dump1090, autoConnect: e.target.checked } })}
            />
            Auto-connect on backend startup
          </label>
        </div>
      </div>

      <div className="settings-actions">
        <button className="action" type="button" onClick={() => onSave(draft)}>
          Save Settings
        </button>
        <span className="status-line">{actionState}</span>
      </div>
    </article>
  )
}
