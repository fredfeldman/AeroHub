import type { AircraftAlert } from '../../types.ts'

/** Whether the operator turned the critical-alert sound on, kept per browser. */
export const SOUND_STORAGE_KEY = 'aerohub.alertSound'

export type Beep = { startSeconds: number; durationSeconds: number; frequencyHz: number }

/** Three high-low pairs, about two seconds in all: distinct from ordinary UI sounds without being a siren. */
export const CRITICAL_ALERT_PATTERN: Beep[] = [0, 0.7, 1.4].flatMap((start) => [
  { startSeconds: start, durationSeconds: 0.22, frequencyHz: 960 },
  { startSeconds: start + 0.26, durationSeconds: 0.22, frequencyHz: 720 },
])

/** Only critical alerts (7500, 7700, unlawful interference, downed) sound; warnings stay silent. */
export function shouldPlayAlertSound(wanted: boolean, alert: Pick<AircraftAlert, 'severity'>): boolean {
  return wanted && alert.severity === 'Critical'
}

export function soundSupported(): boolean {
  return typeof window !== 'undefined' && 'AudioContext' in window
}

export function soundWanted(): boolean {
  try {
    return localStorage.getItem(SOUND_STORAGE_KEY) === 'on'
  } catch {
    return false
  }
}

export function setSoundWanted(wanted: boolean) {
  try {
    if (wanted) {
      localStorage.setItem(SOUND_STORAGE_KEY, 'on')
    } else {
      localStorage.removeItem(SOUND_STORAGE_KEY)
    }
  } catch {
    // Storage blocked: the choice lasts until the page is reloaded.
  }

  window.dispatchEvent(new Event(SOUND_STORAGE_KEY))
}

let context: AudioContext | undefined

/**
 * Browsers only let a page make sound after the user has interacted with it. Ticking the option
 * counts; after a reload, the first click or key press anywhere unlocks it again.
 */
export async function unlockAlertSound(): Promise<void> {
  if (!soundSupported()) {
    return
  }

  context ??= new AudioContext()
  if (context.state === 'suspended') {
    await context.resume().catch(() => undefined)
  }
}

/** True once the browser will actually play sound (false until the first interaction after a reload). */
export function alertSoundReady(): boolean {
  return context?.state === 'running'
}

export function playAlertTone(pattern: Beep[] = CRITICAL_ALERT_PATTERN) {
  if (!context || context.state !== 'running') {
    return
  }

  const now = context.currentTime
  for (const beep of pattern) {
    const oscillator = context.createOscillator()
    const gain = context.createGain()
    const start = now + beep.startSeconds
    const end = start + beep.durationSeconds
    oscillator.type = 'square'
    oscillator.frequency.value = beep.frequencyHz
    // Short ramps avoid clicks at the start and end of each beep.
    gain.gain.setValueAtTime(0, start)
    gain.gain.linearRampToValueAtTime(0.12, start + 0.01)
    gain.gain.setValueAtTime(0.12, end - 0.02)
    gain.gain.linearRampToValueAtTime(0, end)
    oscillator.connect(gain).connect(context.destination)
    oscillator.start(start)
    oscillator.stop(end)
  }
}

/** Sounds a newly raised alert if it is critical and the operator turned the sound on. */
export function soundAlertRaised(alert: AircraftAlert) {
  if (shouldPlayAlertSound(soundWanted(), alert)) {
    playAlertTone()
  }
}

/**
 * Unlocks audio on the first interaction after a reload, if the sound is turned on, then calls
 * onReady so the option can drop its "click anywhere" hint. Returns a remover.
 */
export function unlockAlertSoundOnInteraction(onReady: () => void = () => undefined): () => void {
  const unlock = () => {
    if (soundWanted() && !alertSoundReady()) {
      void unlockAlertSound().then(onReady)
    }
  }
  window.addEventListener('pointerdown', unlock)
  window.addEventListener('keydown', unlock)
  return () => {
    window.removeEventListener('pointerdown', unlock)
    window.removeEventListener('keydown', unlock)
  }
}
