import { useState } from 'react'
import type { HardwareSource, RtlTcpOptions } from '../../types.ts'

const SAMPLE_RATES = [1_024_000, 2_048_000, 2_400_000]

function splitEndpoint(endpoint: string | undefined): { host: string; port: string } {
  const separator = endpoint?.lastIndexOf(':') ?? -1
  return endpoint && separator > 0
    ? { host: endpoint.slice(0, separator), port: endpoint.slice(separator + 1) }
    : { host: '127.0.0.1', port: '1234' }
}

/** Where the rtl_tcp server is and how to tune it. A blank gain means automatic gain. */
export function RtlTcpForm({ source, onConnect }: { source: HardwareSource; onConnect: (options: RtlTcpOptions) => void }) {
  const saved = splitEndpoint(source.endpoint)
  const [host, setHost] = useState(saved.host)
  const [port, setPort] = useState(saved.port)
  const [frequency, setFrequency] = useState(String(source.metrics.tunedFrequencyMHz ?? 1090))
  const [sampleRate, setSampleRate] = useState(SAMPLE_RATES.includes(source.metrics.configuredSampleRateHz) ? source.metrics.configuredSampleRateHz : 2_048_000)
  const [gain, setGain] = useState(source.gainDb === undefined ? '' : String(source.gainDb))
  const connected = source.state === 'Online' || source.state === 'Degraded' || source.state === 'Starting'

  return (
    <form
      className="rtl-tcp-form"
      onSubmit={(event) => {
        event.preventDefault()
        onConnect({
          host: host.trim(),
          port: Number(port),
          frequencyMHz: Number(frequency),
          sampleRateHz: sampleRate,
          gainDb: gain.trim() === '' ? undefined : Number(gain),
        })
      }}
    >
      <label>
        <span>Host</span>
        <input value={host} onChange={(event) => setHost(event.target.value)} disabled={connected} required spellCheck={false} />
      </label>
      <label>
        <span>Port</span>
        <input value={port} onChange={(event) => setPort(event.target.value)} disabled={connected} inputMode="numeric" pattern="[0-9]{1,5}" required />
      </label>
      <label>
        <span>Frequency (MHz)</span>
        <input value={frequency} onChange={(event) => setFrequency(event.target.value)} disabled={connected} inputMode="decimal" required />
      </label>
      <label>
        <span>Sample rate</span>
        <select value={sampleRate} onChange={(event) => setSampleRate(Number(event.target.value))} disabled={connected}>
          {SAMPLE_RATES.map((rate) => (
            <option key={rate} value={rate}>
              {(rate / 1_000_000).toFixed(3)} MS/s
            </option>
          ))}
        </select>
      </label>
      <label>
        <span>Gain (dB)</span>
        <input value={gain} onChange={(event) => setGain(event.target.value)} disabled={connected} inputMode="decimal" placeholder="auto" />
      </label>
      <button className="action" type="submit" disabled={connected}>
        Connect
      </button>
    </form>
  )
}
