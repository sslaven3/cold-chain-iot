import type { ContainerType, Place } from './api/client'

// Reference data for the New shipment form. The API has no endpoints for product
// profiles or places, so these mirror the database:
//   PROFILES: db/migrations/V002__reference_data.sql (product_profiles)
//   PLACES:   db/seed/dev_seed.sql (dev_seed.city), the WV towns the seed trips use
// A town that isn't listed can still be typed in; it just has no coordinates.

export const PROFILE_FOR: Record<ContainerType, { profileId: string; name: string; minC: number; maxC: number }> = {
  can: { profileId: 'can-std', name: 'Aluminum can (standard)', minC: 0, maxC: 29.4 },
  bottle: { profileId: 'bottle-std', name: 'Glass bottle (standard)', minC: 0, maxC: 29.4 },
  keg: { profileId: 'keg-std', name: 'Keg (standard)', minC: 0, maxC: 29.4 },
}

export const PLACES: Place[] = [
  { name: 'Beckley', lat: 37.7782, lon: -81.1882, zip: '25801' },
  { name: 'Charleston', lat: 38.3498, lon: -81.6326, zip: '25301' },
  { name: 'Clarksburg', lat: 39.2806, lon: -80.3445, zip: '26301' },
  { name: 'Elkins', lat: 38.9262, lon: -79.8467, zip: '26241' },
  { name: 'Fairmont', lat: 39.4851, lon: -80.1426, zip: '26554' },
  { name: 'Huntington', lat: 38.4192, lon: -82.4452, zip: '25701' },
  { name: 'Lewisburg', lat: 37.8018, lon: -80.4456, zip: '24901' },
  { name: 'Martinsburg', lat: 39.4562, lon: -77.9639, zip: '25401' },
  { name: 'Morgantown', lat: 39.6295, lon: -79.9559, zip: '26505' },
  { name: 'Parkersburg', lat: 39.2667, lon: -81.5615, zip: '26101' },
  { name: 'Wheeling', lat: 40.064, lon: -80.7209, zip: '26003' },
]

/** A known town's coordinates and ZIP, or just the typed name. */
export function placeFor(name: string): Place {
  const trimmed = name.trim()
  const known = PLACES.find((p) => p.name.toLowerCase() === trimmed.toLowerCase())
  return known ?? { name: trimmed, zip: null, lat: null, lon: null }
}
