import { useLiveStores } from '../../realtime/LiveStoresContext.ts'
import { useStore } from '../../realtime/store.ts'
import { MessageDetail } from './MessageDetail.tsx'
import { viewMessages, type MessageView } from './messageView.ts'

export function MessageDetailPanel({ view }: { view: MessageView }) {
  const messages = useStore(useLiveStores().messages)
  const { selected } = viewMessages(messages, view)

  return (
    <article className="panel" id="decoders">
      <div className="panel-heading">
        <h2>Message Detail</h2>
        <span>{selected?.acars?.label ?? selected?.kind ?? 'No message selected'}</span>
      </div>
      <MessageDetail message={selected} />
    </article>
  )
}
