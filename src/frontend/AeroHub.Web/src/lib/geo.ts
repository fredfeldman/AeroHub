// Center of Maidenhead grid locator EM13pc (near Allen, TX)
export const ALLEN_TX_CENTER: [number, number] = [33.104167, -96.708333]

const EARTH_RADIUS_MILES = 3958.8

export function distanceMilesFromCenter(latitude: number, longitude: number): number {
  const [centerLat, centerLon] = ALLEN_TX_CENTER
  const toRadians = (value: number) => (value * Math.PI) / 180
  const deltaLat = toRadians(latitude - centerLat)
  const deltaLon = toRadians(longitude - centerLon)
  const a =
    Math.sin(deltaLat / 2) ** 2 +
    Math.cos(toRadians(centerLat)) * Math.cos(toRadians(latitude)) * Math.sin(deltaLon / 2) ** 2
  return EARTH_RADIUS_MILES * 2 * Math.atan2(Math.sqrt(a), Math.sqrt(1 - a))
}

export function bearingDegreesFromCenter(latitude: number, longitude: number): number {
  const [centerLat, centerLon] = ALLEN_TX_CENTER
  const toRadians = (value: number) => (value * Math.PI) / 180
  const y = Math.sin(toRadians(longitude - centerLon)) * Math.cos(toRadians(latitude))
  const x =
    Math.cos(toRadians(centerLat)) * Math.sin(toRadians(latitude)) -
    Math.sin(toRadians(centerLat)) * Math.cos(toRadians(latitude)) * Math.cos(toRadians(longitude - centerLon))
  return (((Math.atan2(y, x) * 180) / Math.PI) + 360) % 360
}

export const MILES_TO_METERS = 1609.344
