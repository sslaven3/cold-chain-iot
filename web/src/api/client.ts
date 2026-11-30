// Thin fetch wrapper. Types are the draft in ./types.ts (contracts/api-draft.md);
// switch to generated types once the OpenAPI spec stabilizes.
//
// `npm run dev:mock` (Vite mode "mock") answers from src/mocks/*.json instead of
// Cargo.Api, so pages can be built before their endpoints exist.

import type {
  Alert, NewShipment, Reading, ReviewOutcome, ShipmentDetail, ShipmentSummary, Timeline, Truck,
} from './types'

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

/**
 * A failed write. `errors` holds an ASP.NET ValidationProblem's messages by field
 * ("beerName", "origin.lat", "at"); `detail` holds a ProblemDetails message (409, 401).
 */
export class ApiError extends Error {
  readonly status: number
  readonly errors: Record<string, string[]>

  constructor(status: number, message: string, errors: Record<string, string[]> = {}) {
    super(message)
    this.status = status
    this.errors = errors
  }
}

// The shipment POST endpoints need the API write key (X-Api-Key). The dashboard asks
// for it once and keeps it in this browser only. Storage can be blocked, so both
// helpers fall back quietly.
const KEY_STORAGE = 'coldchain.apiWriteKey'

export function savedWriteKey(): string {
  try { return localStorage.getItem(KEY_STORAGE) ?? '' } catch { return '' }
}

export function saveWriteKey(key: string) {
  try {
    if (key) localStorage.setItem(KEY_STORAGE, key)
    else localStorage.removeItem(KEY_STORAGE)
  } catch { /* the key just isn't remembered */ }
}

// Who acknowledges alerts (audit_log's actor), remembered like the write key.
const NAME_STORAGE = 'coldchain.reviewerName'

export function savedName(): string {
  try { return localStorage.getItem(NAME_STORAGE) ?? '' } catch { return '' }
}

export function saveName(name: string) {
  try {
    if (name) localStorage.setItem(NAME_STORAGE, name)
    else localStorage.removeItem(NAME_STORAGE)
  } catch { /* the name just isn't remembered */ }
}

async function post<T>(path: string, body: unknown): Promise<T> {
  if (usingMocks) throw new ApiError(0, "Mock mode can't change shipments. Run against Cargo.Api.")
  const res = await fetch(`/api${path}`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', 'X-Api-Key': savedWriteKey() },
    body: JSON.stringify(body ?? {}),
  })
  if (res.ok) return res.json() as Promise<T>

  let problem: { title?: string; detail?: string; errors?: Record<string, string[]> } = {}
  try { problem = await res.json() } catch { /* not JSON */ }
  const message = problem.detail ?? problem.title ?? `${res.status} ${res.statusText}`
  throw new ApiError(res.status, message, problem.errors ?? {})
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
  /** newest first; the API returns at most `limit` (default 100, max 500) */
  alerts: (p: { shipmentId?: string; unacknowledged?: boolean; limit?: number } = {}) =>
    get<Alert[]>(`/alerts${q(p)}`),
  /** records a review of an arrived shipment; returns the updated shipment */
  reviewShipment: (shipmentId: string, review: { outcome: ReviewOutcome; reviewer: string; notes?: string }) =>
    post<ShipmentDetail>(`/shipments/${id(shipmentId)}/reviews`, review),
  /** marks an alert acknowledged by `by` and writes an audit entry */
  acknowledgeAlert: (alertId: number, by: string) =>
    post<Alert>(`/alerts/${alertId}/acknowledge`, { by }),
  /** POST /api/shipments: a scheduled shipment, verdict Pending */
  createShipment: (s: NewShipment) => post<ShipmentDetail>('/shipments', s),
  /** `at` is ISO 8601 UTC; omitted means now */
  depart: (shipmentId: string, at?: string) =>
    post<ShipmentDetail>(`/shipments/${id(shipmentId)}/depart`, at ? { at } : {}),
  arrive: (shipmentId: string, at?: string) =>
    post<ShipmentDetail>(`/shipments/${id(shipmentId)}/arrive`, at ? { at } : {}),
}
