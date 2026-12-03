import { useState } from 'react'
import { send } from '../../api/http.ts'
import { useLiveStores } from '../../realtime/LiveStoresContext.ts'
import { logActivity } from '../../realtime/liveStores.ts'
import { refresh } from '../../realtime/refresh.ts'
import { useStore } from '../../realtime/store.ts'
import type { Dump1090ConnectionSnapshot, Dump1090FormState } from '../../types.ts'
import { Dump1090Panel } from './Dump1090Panel.tsx'

export function Dump1090Section() {
  const live = useLiveStores()
  const status = useStore(live.dump1090Status)
  const diagnostics = useStore(live.dump1090Diagnostics)
  const [form, setForm] = useState<Dump1090FormState>({ host: '', port: 8080, jsonPath: '/data/aircraft.json', pollIntervalSeconds: 5 })
  const [actionState, setActionState] = useState('Idle')

  async function connect() {
    if (!form.host.trim()) {
      setActionState('A host is required.')
      return
    }

    setActionState(`Connecting to ${form.host}:${form.port}…`)

    try {
      const response = await send('/api/imports/dump1090/connect', form)

      if (!response.ok) {
        throw new Error(`Connect failed with ${response.status}`)
      }

      const result = (await response.json()) as Dump1090ConnectionSnapshot
      live.dump1090Status.set(result)
      const message = `Connected to ${result.host}:${result.port}${result.jsonPath ?? ''}`
      setActionState(message)
      logActivity(live, `dump1090: ${message}`)
      await refresh.dump1090Diagnostics(live)
    } catch (error) {
      const message = error instanceof Error ? error.message : 'dump1090 connect failed'
      setActionState(message)
      logActivity(live, `dump1090 connect failed: ${message}`)
    }
  }

  async function disconnect() {
    setActionState('Disconnecting…')

    try {
      const response = await send('/api/imports/dump1090/disconnect')

      if (!response.ok) {
        throw new Error(`Disconnect failed with ${response.status}`)
      }

      live.dump1090Status.set((await response.json()) as Dump1090ConnectionSnapshot)
      setActionState('Disconnected')
      logActivity(live, 'dump1090: disconnected')
    } catch (error) {
      const message = error instanceof Error ? error.message : 'dump1090 disconnect failed'
      setActionState(message)
      logActivity(live, `dump1090 disconnect failed: ${message}`)
    }
  }

  return (
    <Dump1090Panel
      status={status}
      diagnostics={diagnostics}
      form={form}
      actionState={actionState}
      onFormChange={setForm}
      onConnect={connect}
      onDisconnect={disconnect}
    />
  )
}
