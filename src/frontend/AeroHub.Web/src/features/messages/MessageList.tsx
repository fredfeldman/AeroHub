import { useState } from 'react'
import { copyToClipboard } from '../../lib/clipboard.ts'
import { formatTime } from '../../lib/format.ts'
import type { NormalizedAviationMessage } from '../../types.ts'
import './messages.css'

export function MessageList({
  messages,
  selectedMessageId,
  onSelect,
  isLoading,
}: {
  messages: NormalizedAviationMessage[]
  selectedMessageId?: string
  onSelect: (messageId: string) => void
  isLoading: boolean
}) {
  const [copiedMessageId, setCopiedMessageId] = useState<string | null>(null)

  if (messages.length === 0) {
    return <p className="empty-state">{isLoading ? 'Loading messages\u2026' : 'No matching messages. Replay the ACARS fixture or change the filter.'}</p>
  }

  async function handleCopyRaw(event: React.MouseEvent, message: NormalizedAviationMessage) {
    event.stopPropagation()
    const copied = await copyToClipboard(message.rawPayload)
    setCopiedMessageId(copied ? message.id : null)
    window.setTimeout(() => setCopiedMessageId((current) => (current === message.id ? null : current)), 1500)
  }

  return (
    <ol className="message-list" aria-label="Recent aviation messages">
      {messages.map((message) => (
        <li key={message.id}>
          <div className={message.id === selectedMessageId ? 'message-card selected' : 'message-card'}>
            <button className="message-card-select" type="button" onClick={() => onSelect(message.id)}>
              <div>
                <strong>{message.acars?.label ?? message.kind}</strong>
                <span>#{message.sequence} / {message.confidence}</span>
              </div>
              <p>{message.summary}</p>
              <small>
                {message.aircraftIdentifier ?? 'Unknown aircraft'} / {message.transport ?? 'Unknown transport'} / {message.frequencyMHz?.toFixed(3) ?? 'n/a'} MHz / {message.provenance.path} / {formatTime(message.receivedAtUtc)}
              </small>
            </button>
            <button
              type="button"
              className="copy-raw-button"
              onClick={(event) => handleCopyRaw(event, message)}
              aria-label={`Copy raw payload for message ${message.sequence}`}
            >
              {copiedMessageId === message.id ? 'Copied' : 'Copy raw'}
            </button>
          </div>
        </li>
      ))}
    </ol>
  )
}
