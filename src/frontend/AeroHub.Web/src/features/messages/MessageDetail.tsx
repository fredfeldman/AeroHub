import { useState } from 'react'
import { copyToClipboard } from '../../lib/clipboard.ts'
import type { NormalizedAviationMessage } from '../../types.ts'
import { DatalinkDetail } from './DatalinkDetail.tsx'
import './messages.css'

export function MessageDetail({ message }: { message?: NormalizedAviationMessage }) {
  const [copyState, setCopyState] = useState('Copy raw payload')

  if (!message) {
    return <p className="empty-state">Select an ACARS message to inspect parsed fields and raw payload.</p>
  }

  const rawPayload = message.rawPayload

  async function handleCopyRawPayload() {
    const copied = await copyToClipboard(rawPayload)
    setCopyState(copied ? 'Copied to clipboard' : 'Copy failed')
    window.setTimeout(() => setCopyState('Copy raw payload'), 1500)
  }

  return (
    <div className="detail">
      <dl className="metrics compact">
        <div>
          <dt>Label</dt>
          <dd>{message.acars?.label ?? 'n/a'}</dd>
        </div>
        <div>
          <dt>Sublabel</dt>
          <dd>{message.acars?.sublabel ?? message.acars?.preamble ?? 'n/a'}</dd>
        </div>
        <div>
          <dt>Category</dt>
          <dd>{message.acars?.applicationCategory ?? 'Unknown'}</dd>
        </div>
        <div>
          <dt>Aircraft</dt>
          <dd>{message.aircraftIdentifier ?? message.datalink?.aircraftIdentifier ?? 'Unknown'}</dd>
        </div>
      </dl>
      {message.datalink ? <DatalinkDetail message={message} /> : null}
      <div className="raw-payload-heading">
        <span>Raw payload</span>
        <button type="button" className="copy-raw-button" onClick={handleCopyRawPayload}>
          {copyState}
        </button>
      </div>
      <pre>{rawPayload}</pre>
      {message.warnings.length > 0 ? (
        <ul className="warnings">
          {message.warnings.map((warning) => (
            <li key={warning.code}>
              <strong>{warning.code}</strong>
              <span>{warning.message}</span>
            </li>
          ))}
        </ul>
      ) : (
        <p className="empty-state">No parser warnings.</p>
      )}
    </div>
  )
}
