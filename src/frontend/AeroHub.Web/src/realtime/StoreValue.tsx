import type { ReactNode } from 'react'
import { useStore, type Store } from './store.ts'

/**
 * Subscribes just this subtree to one store, so a fast-changing feed re-renders the few
 * elements that show it instead of the whole console.
 */
export function StoreValue<T>({ store, children }: { store: Store<T>; children: (value: T) => ReactNode }) {
  return children(useStore(store))
}
