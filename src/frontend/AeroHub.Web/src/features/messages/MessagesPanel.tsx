import { useState } from 'react'
import { send } from '../../api/http.ts'
import { useLiveStores } from '../../realtime/LiveStoresContext.ts'
import { refresh, refreshInOrder } from '../../realtime/refresh.ts'
import { useStore } from '../../realtime/store.ts'
import { MessageList } from './MessageList.tsx'
import { viewMessages, type MessageView } from './messageView.ts'

export function MessagesPanel({ view, onFilterChange, onSelect }: { view: MessageView; onFilterChange(filter: string): void; onSelect(messageId: string): void }) {
  const live = useLiveStores()
  const messages = useStore(live.messages)
  const isInitialLoad = useStore(live.isInitialLoad)
  const [replayState, setReplayState] = useState('Idle')
  const { filtered, selected } = viewMessages(messages, view)

  async function replayAcarsFixture() {
    setReplayState('Publishing fixture')

    try {
      const response = await send('/api/fixtures/replay/acars')

      if (!response.ok) {
        throw new Error(`Replay failed with ${response.status}`)
      }

      const result = (await response.json()) as { fixtureName: string; publishedMessages: number }
      setReplayState(`${result.fixtureName}: ${result.publishedMessages} messages`)
      await refreshInOrder(live, [refresh.messages, refresh.storage])
    } catch (error) {
      setReplayState(error instanceof Error ? error.message : 'Replay failed')
    }
  }

  return (
    <article className="panel" id="messages">
      <div className="panel-heading">
        <h2>Messages</h2>
        <span>{filtered.length} shown / {messages.length} recent</span>
      </div>
      <button className="action" type="button" onClick={replayAcarsFixture}>
        Replay ACARS Fixture
      </button>
      <p className="panel-copy status-line">{replayState}</p>
      <label className="filter">
        <span>Filter</span>
        <select value={view.filter} onChange={(event) => onFilterChange(event.target.value)}>
          <option value="all">All Messages</option>
          <option value="Confirmed">Confirmed</option>
          <option value="Candidate">Candidate</option>
          <option value="Observed">Observed</option>
          <option value="Unknown">Unknown</option>
          <option value="warnings">Warnings</option>
        </select>
      </label>
      <MessageList messages={filtered} selectedMessageId={selected?.id} onSelect={onSelect} isLoading={isInitialLoad} />
    </article>
  )
}
