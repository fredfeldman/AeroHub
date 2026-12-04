import { useEffect, useState } from 'react'
import {
  SOUND_STORAGE_KEY,
  alertSoundReady,
  playAlertTone,
  setSoundWanted,
  soundSupported,
  soundWanted,
  unlockAlertSound,
  unlockAlertSoundOnInteraction,
} from './sound.ts'

/**
 * "Play a sound for critical alerts". Ticking it plays the alarm once so the operator knows what
 * to listen for. After a reload the browser keeps the page silent until the first click or key press.
 */
export function AlertSoundToggle() {
  const supported = soundSupported()
  const [wanted, setWanted] = useState(soundWanted)
  const [ready, setReady] = useState(alertSoundReady)

  useEffect(() => {
    const refresh = () => {
      setWanted(soundWanted())
      setReady(alertSoundReady())
    }
    const removeUnlock = unlockAlertSoundOnInteraction(refresh)
    window.addEventListener(SOUND_STORAGE_KEY, refresh)
    window.addEventListener('storage', refresh)
    return () => {
      removeUnlock()
      window.removeEventListener(SOUND_STORAGE_KEY, refresh)
      window.removeEventListener('storage', refresh)
    }
  }, [])

  async function toggle(checked: boolean) {
    setSoundWanted(checked)
    if (checked) {
      await unlockAlertSound()
      playAlertTone()
      setReady(alertSoundReady())
    }
  }

  const hint = !supported ? 'not available in this browser' : wanted && !ready ? 'click anywhere on the page to enable' : undefined

  return (
    <label className="flight-track-toggle">
      <input type="checkbox" checked={supported && wanted} disabled={!supported} onChange={(event) => void toggle(event.target.checked)} />
      Play a sound for critical alerts{hint ? ` (${hint})` : ''}
    </label>
  )
}
