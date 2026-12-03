import type { NormalizedAviationMessage } from '../../types.ts'

export type MessageView = { filter: string; selectedMessageId: string | null }

/** Applies the list filter and picks the selected message, falling back to the first shown. */
export function viewMessages(messages: NormalizedAviationMessage[], { filter, selectedMessageId }: MessageView) {
  const filtered = messages.filter((message) => {
    if (filter === 'all') {
      return true
    }

    if (filter === 'warnings') {
      return message.warnings.length > 0
    }

    return message.confidence === filter
  })
  const selected = messages.find((message) => message.id === selectedMessageId) ?? filtered[0]

  return { filtered, selected }
}
