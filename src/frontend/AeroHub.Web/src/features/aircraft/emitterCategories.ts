import helicopterIconUrl from '../../assets/aircraft-icons/helicopter.png'
import planeIconUrl from '../../assets/aircraft-icons/plane.png'
import turbopropIconUrl from '../../assets/aircraft-icons/turboprop.png'
import unknownTypeIconUrl from '../../assets/aircraft-icons/unknown.png'

type EmitterCategoryInfo = {
  iconUrl: string
  label: string
  rotatable: boolean
}

export const EMITTER_CATEGORY_INFO: Record<string, EmitterCategoryInfo> = {
  A1: { iconUrl: turbopropIconUrl, label: 'Light', rotatable: true },
  A2: { iconUrl: turbopropIconUrl, label: 'Small', rotatable: true },
  A3: { iconUrl: planeIconUrl, label: 'Large', rotatable: true },
  A4: { iconUrl: planeIconUrl, label: 'High vortex large', rotatable: true },
  A5: { iconUrl: planeIconUrl, label: 'Heavy', rotatable: true },
  A6: { iconUrl: planeIconUrl, label: 'High performance', rotatable: true },
  A7: { iconUrl: helicopterIconUrl, label: 'Rotorcraft', rotatable: false },
  B1: { iconUrl: unknownTypeIconUrl, label: 'Glider/sailplane', rotatable: false },
  B2: { iconUrl: unknownTypeIconUrl, label: 'Lighter-than-air', rotatable: false },
  B4: { iconUrl: turbopropIconUrl, label: 'Ultralight', rotatable: true },
  B6: { iconUrl: unknownTypeIconUrl, label: 'UAV/drone', rotatable: false },
}

export const DEFAULT_CATEGORY_INFO: EmitterCategoryInfo = { iconUrl: unknownTypeIconUrl, label: 'Unknown type', rotatable: false }

export function describeEmitterCategory(category?: string): string {
  if (!category) {
    return 'Unknown type'
  }

  return EMITTER_CATEGORY_INFO[category]?.label ?? `Category ${category}`
}
