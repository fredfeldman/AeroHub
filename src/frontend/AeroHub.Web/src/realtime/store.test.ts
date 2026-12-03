import { describe, expect, it, vi } from 'vitest'
import { createStore, upsertBy } from './store.ts'

describe('createStore', () => {
  it('accepts values and updater functions like a useState setter', () => {
    const store = createStore(1)
    store.set(5)
    store.set((current) => current * 2)
    expect(store.get()).toBe(10)
  })

  it('notifies subscribers on change and stops after unsubscribe', () => {
    const store = createStore('a')
    const listener = vi.fn()
    const unsubscribe = store.subscribe(listener)

    store.set('b')
    unsubscribe()
    store.set('c')

    expect(listener).toHaveBeenCalledTimes(1)
  })

  it('skips notification when the value is unchanged', () => {
    const list = [1, 2]
    const store = createStore(list)
    const listener = vi.fn()
    store.subscribe(listener)

    store.set(list)
    store.set((current) => current)

    expect(listener).not.toHaveBeenCalled()
  })
})

describe('upsertBy', () => {
  const byId = (item: { id: string }) => item.id
  const byIdDescending = (items: { id: string; n: number }[]) => [...items].sort((a, b) => b.id.localeCompare(a.id))

  it('replaces an existing item by key', () => {
    const result = upsertBy([{ id: 'a', n: 1 }, { id: 'b', n: 1 }], { id: 'a', n: 2 }, byId, byIdDescending)
    expect(result).toEqual([{ id: 'b', n: 1 }, { id: 'a', n: 2 }])
  })

  it('applies the limit after sorting', () => {
    const result = upsertBy([{ id: 'a', n: 1 }, { id: 'b', n: 1 }], { id: 'c', n: 1 }, byId, byIdDescending, 2)
    expect(result.map(byId)).toEqual(['c', 'b'])
  })
})
