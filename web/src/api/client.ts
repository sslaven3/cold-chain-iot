// Thin fetch wrapper. Types are the draft in ./types.ts (contracts/api-draft.md);
// switch to generated types once the OpenAPI spec stabilizes.
//
// `npm run dev:mock` (Vite mode "mock") answers from src/mocks/*.json instead of
// Cargo.Api, so pages can be built before their endpoints exist.

import type { Alert, Reading, ShipmentDetail, ShipmentSummary, Timeline, Truck } from './types'

export type * from './types'

export const usingMocks = import.meta.env.MODE === 'mock'

async function get<T>(path: string): Promise<T> {
  if (usingMocks) {
    const { mockGet } = await import('./mock')
    return mockGet<T>(path)
  }
  const res = await fetch(`/api${path}`)
  if (!res.ok) throw new Error(`${res.status} ${res.statusText} on ${path}`)
  return res.json() as Promise<T>
}

const q = (params: Record<string, string | number | boolean | undefined>) => {
  const s = new URLSearchParams()
  for (const [k, v] of Object.entries(params)) if (v !== undefined) s.set(k, String(v))
  const str = s.toString()
  return str ? `?${str}` : ''
}

const id = encodeURIComponent

// /api/readings returns at most 1000 rows per call, newest first.
const PAGE = 1000
const readingKey = (r: Reading) => `${r.truckId}/${r.bootId}/${r.seq}`

/**
 * Every reading for a shipment, oldest first. Pages backwards with `to` (inclusive, so
 * the boundary row repeats and is dropped) until a short page comes back.
 */
async function shipmentReadings(shipmentId: string): Promise<Reading[]> {
  const seen = new Map<string, Reading>()
  let to: string | undefined
  for (let page = 0; page < 100; page++) {
    const batch = await api.readings({ shipmentId, to, limit: PAGE })
    let added = 0
    for (const r of batch) {
      if (!seen.has(readingKey(r))) {
        seen.set(readingKey(r), r)
        added++
      }
    }
    if (batch.length < PAGE || added === 0) break
    to = batch.reduce((oldest, r) => (Date.parse(r.eventTime) < Date.parse(oldest) ? r.eventTime : oldest),
      batch[0].eventTime)
  }
  return [...seen.values()].sort((a, b) => Date.parse(a.eventTime) - Date.parse(b.eventTime))
}

export const api = {
  trucks: () => get<Truck[]>('/trucks'),
  shipments: () => get<ShipmentSummary[]>('/shipments'),
  shipment: (shipmentId: string) => get<ShipmentDetail>(`/shipments/${id(shipmentId)}`),
  timeline: (shipmentId: string) => get<Timeline>(`/shipments/${id(shipmentId)}/timeline`),
  readings: (p: { shipmentId?: string; truckId?: string; from?: string; to?: string; limit?: number }) =>
    get<Reading[]>(`/readings${q(p)}`),
  shipmentReadings,
  /** the truck's newest reading, or null if it has never reported */
  latestReading: async (truckId: string) => (await api.readings({ truckId, limit: 1 }))[0] ?? null,
  alerts: (p: { shipmentId?: string; unacknowledged?: boolean } = {}) =>
    get<Alert[]>(`/alerts${q(p)}`),
}
