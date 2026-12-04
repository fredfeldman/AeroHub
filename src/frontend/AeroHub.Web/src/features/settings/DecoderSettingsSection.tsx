import { useState } from 'react'
import { send } from '../../api/http.ts'
import { useLiveStores } from '../../realtime/LiveStoresContext.ts'
import { logActivity } from '../../realtime/liveStores.ts'
import { refresh } from '../../realtime/refresh.ts'
import { useStore } from '../../realtime/store.ts'
import type { DecoderSettings } from '../../types.ts'
import { DecoderSettingsPanel } from './DecoderSettingsPanel.tsx'

export function DecoderSettingsSection() {
  const live = useLiveStores()
  const settings = useStore(live.decoderSettings)
  const [actionState, setActionState] = useState('Idle')

  async function save(newSettings: DecoderSettings): Promise<boolean> {
    setActionState('Saving settings…')

    try {
      const response = await send('/api/settings', newSettings, 'PUT')

      if (!response.ok) {
        throw new Error(`Failed to save settings: ${response.status}`)
      }

      live.decoderSettings.set((await response.json()) as DecoderSettings)
      setActionState('Settings saved')
      logActivity(live, 'Decoder settings updated & persisted')
      await refresh.settings(live)
      return true
    } catch (error) {
      setActionState(error instanceof Error ? error.message : 'Save failed')
      return false
    }
  }

  return <DecoderSettingsPanel settings={settings} actionState={actionState} onSave={save} />
}
