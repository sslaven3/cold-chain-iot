// Builds a shipment's Timeline in the browser from /api/readings and its excursions,
// using the rules in contracts/api-draft.md ("Timeline rules"). The server-side
// /timeline endpoint is stretch; the shape is the same, so the chart works with either.

import type { BandState, Reading, ShipmentDetail, Timeline, TimelineBand, TimelinePoint } from './api/client'

const BUCKET_MIN = 5
const MINUTE = 60_000

const ms = (iso: string) => Date.parse(iso)
const probes = (r: Reading) => r.cargoTempC.filter((t): t is number => t != null)

export function buildTimeline(shipment: ShipmentDetail, readings: Reading[], now = Date.now()): Timeline {
  const base = { shipmentId: shipment.shipmentId, bucketMinutes: BUCKET_MIN }
  if (!shipment.departedAt) return { ...base, from: null, to: null, bands: [], series: [] }

  const from = ms(shipment.departedAt)
  const to = shipment.arrivedAt ? ms(shipment.arrivedAt) : now
  const inWindow = readings.filter((r) => ms(r.eventTime) >= from && ms(r.eventTime) <= to)

  return {
    ...base,
    from: new Date(from).toISOString(),
    to: new Date(to).toISOString(),
    bands: bands(inWindow, shipment, from, to),
    series: series(inWindow),
  }
}

/** One point per minute that has readings. Minutes without any have no point. */
function series(readings: Reading[]): TimelinePoint[] {
  const byMinute = new Map<number, Reading[]>()
  for (const r of readings) {
    const minute = Math.floor(ms(r.eventTime) / MINUTE) * MINUTE
    byMinute.set(minute, [...(byMinute.get(minute) ?? []), r])
  }
  const points: TimelinePoint[] = []
  for (const [minute, rs] of [...byMinute].sort((a, b) => a[0] - b[0])) {
    const temps = rs.flatMap(probes)
    if (temps.length === 0) continue   // every probe failed: no temperature to plot
    const ambient = rs.map((r) => r.ambientTempC).filter((t): t is number => t != null)
    points.push({
      t: new Date(minute).toISOString(),
      cargoMinC: Math.min(...temps),
      cargoMaxC: Math.max(...temps),
      ambientC: ambient.length ? ambient.reduce((a, b) => a + b, 0) / ambient.length : null,
      doorOpen: rs.some((r) => r.doorOpen),
      buffered: rs.every((r) => r.buffered),
    })
  }
  return points
}

/** 5-minute bands from departure; each gets the first state that applies. */
function bands(readings: Reading[], shipment: ShipmentDetail, from: number, to: number): TimelineBand[] {
  const out: TimelineBand[] = []
  const excursions = shipment.excursions.map((e) => [ms(e.startedAt), e.endedAt ? ms(e.endedAt) : to])
  let i = 0
  for (let start = from; start < to; start += BUCKET_MIN * MINUTE) {
    const end = Math.min(start + BUCKET_MIN * MINUTE, to)
    const inBand: Reading[] = []
    while (i < readings.length && ms(readings[i].eventTime) < end) inBand.push(readings[i++])
    const temps = inBand.flatMap(probes)

    let state: BandState
    if (inBand.length === 0) state = 'no_data'
    else if (excursions.some(([s, e]) => s <= end && e >= start)) state = 'excursion'
    else if (inBand.every((r) => r.buffered)) state = 'backfilled'
    else state = 'safe'

    out.push({
      start: new Date(start).toISOString(),
      end: new Date(end).toISOString(),
      state,
      readings: inBand.length,
      cargoMinC: temps.length ? Math.min(...temps) : null,
      cargoMaxC: temps.length ? Math.max(...temps) : null,
    })
  }
  return out
}

/** Merged runs of no_data bands, for listing "No Data" periods. */
export function noDataPeriods(timeline: Timeline): { start: string; end: string }[] {
  const runs: { start: string; end: string }[] = []
  for (const b of timeline.bands) {
    if (b.state !== 'no_data') continue
    const last = runs[runs.length - 1]
    if (last && last.end === b.start) last.end = b.end
    else runs.push({ start: b.start, end: b.end })
  }
  return runs
}
