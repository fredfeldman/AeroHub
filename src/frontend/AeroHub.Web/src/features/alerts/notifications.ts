import type { AircraftAlert } from '../../types.ts'
import { describeAlertAircraft } from './alerts.ts'

/** Whether the operator turned desktop notifications on, kept per browser. */
export const NOTIFICATIONS_STORAGE_KEY = 'aerohub.alertNotifications'

export type NotificationSupport = 'unsupported' | 'default' | 'granted' | 'denied'

/** What the browser allows: no Notification API (or not a secure context), or its permission state. */
export function notificationSupport(): NotificationSupport {
  if (typeof window === 'undefined' || !('Notification' in window) || !window.isSecureContext) {
    return 'unsupported'
  }

  return Notification.permission
}

export function notificationsWanted(): boolean {
  try {
    return localStorage.getItem(NOTIFICATIONS_STORAGE_KEY) === 'on'
  } catch {
    return false
  }
}

export function setNotificationsWanted(wanted: boolean) {
  try {
    if (wanted) {
      localStorage.setItem(NOTIFICATIONS_STORAGE_KEY, 'on')
    } else {
      localStorage.removeItem(NOTIFICATIONS_STORAGE_KEY)
    }
  } catch {
    // Storage blocked: the choice lasts until the page is reloaded.
  }

  window.dispatchEvent(new Event(NOTIFICATIONS_STORAGE_KEY))
}

/**
 * Notify only when it adds something: the operator wants it, the browser allows it, and the
 * console is not in front of them (they would already see the banner otherwise).
 */
export function shouldNotify(state: { wanted: boolean; support: NotificationSupport; consoleInView: boolean }): boolean {
  return state.wanted && state.support === 'granted' && !state.consoleInView
}

/** Title and options for one alert. The tag stops a reconnect replay from stacking duplicates. */
export function alertNotificationContent(alert: AircraftAlert): { title: string; options: NotificationOptions } {
  const details = [
    alert.squawk ? `Squawk ${alert.squawk}` : undefined,
    alert.altitudeFeet !== undefined ? `${alert.altitudeFeet.toLocaleString('en-US')} ft` : undefined,
    alert.aircraftIdentifier,
  ].filter((part) => part !== undefined)

  return {
    title: `${alert.severity === 'Critical' ? 'EMERGENCY' : 'Alert'}: ${describeAlertAircraft(alert)}`,
    options: {
      body: `${alert.description}\n${details.join(' · ')}`,
      tag: `aerohub-alert-${alert.id}`,
      // Critical alerts stay on screen until dismissed; warnings fade like any other notification.
      requireInteraction: alert.severity === 'Critical',
    },
  }
}

let showAircraft: ((aircraftIdentifier: string) => void) | undefined

/** The map registers this so clicking a notification selects the aircraft. Returns an unregister. */
export function onNotificationShowAircraft(handler: (aircraftIdentifier: string) => void): () => void {
  showAircraft = handler
  return () => {
    if (showAircraft === handler) {
      showAircraft = undefined
    }
  }
}

/** Shows a desktop notification for a newly raised alert, if wanted, allowed and useful. */
export function notifyAlertRaised(alert: AircraftAlert) {
  const support = notificationSupport()
  if (support !== 'granted') {
    return
  }

  const consoleInView = document.visibilityState === 'visible' && document.hasFocus()
  if (!shouldNotify({ wanted: notificationsWanted(), support, consoleInView })) {
    return
  }

  try {
    const { title, options } = alertNotificationContent(alert)
    const notification = new Notification(title, options)
    notification.onclick = () => {
      window.focus()
      showAircraft?.(alert.aircraftIdentifier)
      notification.close()
    }
  } catch {
    // Some browsers (Android Chrome) only allow notifications from a service worker; the banner still shows.
  }
}
