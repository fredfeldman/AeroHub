export function formatHz(value: number) {
  if (value >= 1000000) {
    return `${(value / 1000000).toFixed(2)} MHz`
  }

  if (value >= 1000) {
    return `${(value / 1000).toFixed(0)} kHz`
  }

  return `${value.toFixed(0)} Hz`
}

export function formatCoordinate(latitude?: number | null, longitude?: number | null) {
  if (latitude == null || longitude == null) {
    return 'n/a'
  }

  return `${latitude.toFixed(3)}, ${longitude.toFixed(3)}`
}

export function formatBytes(value: number) {
  if (value >= 1024 * 1024 * 1024) {
    return `${(value / (1024 * 1024 * 1024)).toFixed(2)} GB`
  }

  if (value >= 1024 * 1024) {
    return `${(value / (1024 * 1024)).toFixed(2)} MB`
  }

  if (value >= 1024) {
    return `${(value / 1024).toFixed(1)} KB`
  }

  return `${value.toFixed(0)} B`
}

export function formatAge(iso: string): string {
  const ageSeconds = Math.max(0, Math.round((Date.now() - new Date(iso).getTime()) / 1000))

  if (ageSeconds < 60) {
    return `${ageSeconds}s ago`
  }

  return `${Math.round(ageSeconds / 60)}m ago`
}

export function formatTime(iso?: string) {
  if (!iso) {
    return 'n/a'
  }

  const parsed = new Date(iso)

  if (Number.isNaN(parsed.getTime())) {
    return 'n/a'
  }

  return parsed.toLocaleTimeString()
}
