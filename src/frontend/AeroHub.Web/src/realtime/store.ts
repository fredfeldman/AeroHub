import { useSyncExternalStore } from 'react'

export type SetStateAction<T> = T | ((current: T) => T)

/**
 * A minimal external store. `set` has the same signature as a useState setter, so code that
 * used to update React state can update a store instead, and only the components that read
 * the store re-render.
 */
export type Store<T> = {
  get(): T
  set(action: SetStateAction<T>): void
  subscribe(listener: () => void): () => void
}

export function createStore<T>(initial: T): Store<T> {
  let value = initial
  const listeners = new Set<() => void>()

  return {
    get: () => value,
    set(action) {
      const next = typeof action === 'function' ? (action as (current: T) => T)(value) : action

      if (Object.is(next, value)) {
        return
      }

      value = next
      listeners.forEach((listener) => listener())
    },
    subscribe(listener) {
      listeners.add(listener)
      return () => {
        listeners.delete(listener)
      }
    },
  }
}

export function useStore<T>(store: Store<T>): T {
  return useSyncExternalStore(store.subscribe, store.get)
}

/**
 * Keeps the newest item per key at the front of a list, re-sorted and bounded: the shape
 * every "snapshot then incremental updates" hub feed uses.
 */
export function upsertBy<T>(current: readonly T[], item: T, key: (value: T) => string, sort: (values: T[]) => T[], limit?: number): T[] {
  const itemKey = key(item)
  const merged = sort([item, ...current.filter((existing) => key(existing) !== itemKey)])
  return limit === undefined ? merged : merged.slice(0, limit)
}
