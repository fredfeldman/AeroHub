import { useState } from 'react'
import type { DecoderSettings } from '../../types.ts'
import { applyFormFields } from './settingsDraft.ts'
import './settings.css'

export function DecoderSettingsPanel({
  settings,
  actionState,
  onSave,
}: {
  settings: DecoderSettings | null
  actionState: string
  /** Resolves true once the settings are saved. */
  onSave: (settings: DecoderSettings) => Promise<boolean>
}) {
  // Until the operator edits something the form shows the live settings, which other panels
  // update in the background; after an edit it shows the draft, so those updates can't wipe
  // unsaved changes.
  const [draft, setDraft] = useState<DecoderSettings | null>(null)
  const shown = draft ?? settings

  async function save() {
    if (settings && shown && (await onSave(applyFormFields(settings, shown)))) {
      setDraft(null)
    }
  }

  if (!shown) {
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
              value={shown.staleTrackTimeoutMinutes}
              onChange={(e) => setDraft({ ...shown, staleTrackTimeoutMinutes: Number(e.target.value) })}
            />
          </label>
        </div>

        <div className="settings-section">
          <h3>WEFAX Decoder Defaults</h3>
          <label className="settings-field">
            Default IOC
            <input
              type="number"
              value={shown.wefax.ioc}
              onChange={(e) => setDraft({ ...shown, wefax: { ...shown.wefax, ioc: Number(e.target.value) } })}
            />
          </label>
          <label className="settings-field">
            Line Rate (RPM)
            <input
              type="number"
              value={shown.wefax.lineRateRpm}
              onChange={(e) => setDraft({ ...shown, wefax: { ...shown.wefax, lineRateRpm: Number(e.target.value) } })}
            />
          </label>
        </div>

        <div className="settings-section">
          <h3>dump1090 Network Options</h3>
          <label className="settings-field">
            Default Host
            <input
              type="text"
              value={shown.dump1090.host ?? ''}
              onChange={(e) => setDraft({ ...shown, dump1090: { ...shown.dump1090, host: e.target.value } })}
              placeholder="e.g. 192.168.50.23"
            />
          </label>
          <label className="settings-field checkbox-field">
            <input
              type="checkbox"
              checked={shown.dump1090.autoConnect}
              onChange={(e) => setDraft({ ...shown, dump1090: { ...shown.dump1090, autoConnect: e.target.checked } })}
            />
            Auto-connect on backend startup
          </label>
        </div>
      </div>

      <div className="settings-actions">
        <button className="action" type="button" onClick={() => void save()}>
          Save Settings
        </button>
        <span className="status-line">{actionState}</span>
      </div>
    </article>
  )
}
