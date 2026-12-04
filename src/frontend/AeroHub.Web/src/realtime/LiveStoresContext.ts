import { createContext, useContext } from 'react'
import type { LiveStores } from './liveStores.ts'

export const LiveStoresContext = createContext<LiveStores | null>(null)

export function useLiveStores(): LiveStores {
  const stores = useContext(LiveStoresContext)

  if (stores === null) {
    throw new Error('useLiveStores must be used inside a LiveStoresContext provider.')
  }

  return stores
}
