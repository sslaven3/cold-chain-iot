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
  const h = Math.floor(min / 60), m = min % 60
  return m ? `${h} h ${m} min` : `${h} h`
}

export const between = (from: string, to: string) =>
  fmtDuration(new Date(to).getTime() - new Date(from).getTime())

export const fmtTemp = (c: number | null | undefined) => (c == null ? '—' : `${c.toFixed(1)} °C`)

export const statusLabel = { scheduled: 'Scheduled', in_transit: 'In transit', arrived: 'Arrived' }
