import type { FlagType } from './api/client'

// Display helpers. The API speaks UTC; the dashboard shows West Virginia (Eastern) time.

const TZ = 'America/New_York'

const dateTime = new Intl.DateTimeFormat('en-US', {
  timeZone: TZ, month: 'short', day: 'numeric', hour: 'numeric', minute: '2-digit',
})
const timeOnly = new Intl.DateTimeFormat('en-US', {
  timeZone: TZ, hour: 'numeric', minute: '2-digit',
})
const tzName = new Intl.DateTimeFormat('en-US', { timeZone: TZ, timeZoneName: 'short' })

export const fmtDateTime = (iso: string | null | undefined) =>
  iso ? dateTime.format(new Date(iso)) : '—'

export const fmtTime = (t: string | number) => timeOnly.format(new Date(t))

/** "EDT" or "EST", for the given moment */
export const tzLabel = (t: string | number = Date.now()) =>
  tzName.formatToParts(new Date(t)).find((p) => p.type === 'timeZoneName')?.value ?? 'ET'

export function fmtDuration(ms: number) {
  const min = Math.round(ms / 60_000)
  if (min < 60) return `${min} min`
  if (min >= 48 * 60) return `${Math.round(min / (24 * 60))} days`
  const h = Math.floor(min / 60), m = min % 60
  return m ? `${h} h ${m} min` : `${h} h`
}

export const between = (from: string, to: string) =>
  fmtDuration(new Date(to).getTime() - new Date(from).getTime())

// The API speaks °C; the dashboard shows °F. Every temperature goes through these.
export const cToF = (c: number) => (c * 9) / 5 + 32

/** a temperature difference, such as degree-minutes: no +32 offset */
export const deltaCToF = (c: number) => (c * 9) / 5

export const fmtF = (f: number | null | undefined) => (f == null ? '—' : `${f.toFixed(1)} °F`)

export const fmtTemp = (c: number | null | undefined) => (c == null ? '—' : fmtF(cToF(c)))

export const statusLabel = { scheduled: 'Scheduled', in_transit: 'In transit', arrived: 'Arrived' }

/**
 * The shipment's stored flags plus the type of every excursion found on it. Until the
 * verdict step exists (stretch), the processor writes excursions but never
 * shipments.flag_types, so a live shipment's own flags stay empty.
 */
export const shownFlags = (flags: FlagType[], excursionTypes: FlagType[]): FlagType[] =>
  [...new Set([...flags, ...excursionTypes])]
