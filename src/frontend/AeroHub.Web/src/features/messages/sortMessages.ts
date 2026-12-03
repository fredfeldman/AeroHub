import type { NormalizedAviationMessage } from '../../types.ts'

export function sortMessages(messages: NormalizedAviationMessage[]) {
  return [...messages].sort((left, right) => right.sequence - left.sequence)
}
