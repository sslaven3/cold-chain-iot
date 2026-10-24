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

export const api = {
  trucks: () => get<Truck[]>('/trucks'),
  shipments: () => get<ShipmentSummary[]>('/shipments'),
  shipment: (shipmentId: string) => get<ShipmentDetail>(`/shipments/${id(shipmentId)}`),
  timeline: (shipmentId: string) => get<Timeline>(`/shipments/${id(shipmentId)}/timeline`),
  readings: (p: { shipmentId?: string; truckId?: string; from?: string; to?: string; limit?: number }) =>
    get<Reading[]>(`/readings${q(p)}`),
  alerts: (p: { shipmentId?: string; unacknowledged?: boolean } = {}) =>
    get<Alert[]>(`/alerts${q(p)}`),
}
