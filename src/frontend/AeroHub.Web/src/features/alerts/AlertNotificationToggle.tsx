import { useEffect, useState } from 'react'
import {
  NOTIFICATIONS_STORAGE_KEY,
  notificationSupport,
  notificationsWanted,
  setNotificationsWanted,
  type NotificationSupport,
} from './notifications.ts'

const HINTS: Partial<Record<NotificationSupport, string>> = {
  unsupported: 'not available in this browser',
  denied: 'blocked in browser settings',
}

/**
 * "Desktop notifications for emergency alerts". Turning it on asks the browser for permission;
 * the choice is remembered in this browser only.
 */
export function AlertNotificationToggle() {
  const [support, setSupport] = useState(notificationSupport)
  const [wanted, setWanted] = useState(notificationsWanted)

  useEffect(() => {
    // Another tab, or a permission change in browser settings, while this page is open.
    const refresh = () => {
      setSupport(notificationSupport())
      setWanted(notificationsWanted())
    }
    window.addEventListener(NOTIFICATIONS_STORAGE_KEY, refresh)
    window.addEventListener('storage', refresh)
    window.addEventListener('focus', refresh)
    return () => {
      window.removeEventListener(NOTIFICATIONS_STORAGE_KEY, refresh)
      window.removeEventListener('storage', refresh)
      window.removeEventListener('focus', refresh)
    }
  }, [])

  async function toggle(checked: boolean) {
    if (!checked) {
      setNotificationsWanted(false)
      return
    }

    const permission = support === 'default' ? await Notification.requestPermission() : support
    setSupport(permission)
    setNotificationsWanted(permission === 'granted')
  }

  const hint = HINTS[support]
  const disabled = support === 'unsupported' || support === 'denied'

  return (
    <label className="flight-track-toggle">
      <input type="checkbox" checked={wanted && support === 'granted'} disabled={disabled} onChange={(event) => void toggle(event.target.checked)} />
      Desktop notifications for emergency alerts{hint ? ` (${hint})` : ''}
    </label>
  )
}
