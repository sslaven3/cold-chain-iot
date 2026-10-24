// Mock Cargo.Api for `npm run dev:mock`: answers the draft endpoints from src/mocks/*.json,
// which web/mocks/make-mocks.sh generates from the dev seed. Loaded only when
// in mock mode, so it isn't part of the production bundle.

import type { Alert, Reading } from './types'

const files = import.meta.glob<unknown>('../mocks/*.json', { import: 'default' })

async function load<T>(name: string): Promise<T> {
  const loader = files[`../mocks/${name}.json`]
  if (!loader) throw new Error(`404 Not Found (mock: no ${name}.json)`)
  return (await loader()) as T
}

// Enough latency to see loading states.
const delay = () => new Promise((r) => setTimeout(r, 150))

export async function mockGet<T>(path: string): Promise<T> {
  await delay()
  const url = new URL(path, 'http://mock')
  const p = url.searchParams
  const parts = url.pathname.split('/').filter(Boolean).map(decodeURIComponent)

  switch (parts[0]) {
    case 'trucks':
      return load<T>('trucks')
    case 'shipments':
      if (parts.length === 1) return load<T>('shipments')
      if (parts.length === 2) return load<T>(`shipment-${parts[1]}`)
      if (parts[2] === 'timeline') return load<T>(`timeline-${parts[1]}`)
      break
    case 'alerts': {
      let alerts = await load<Alert[]>('alerts')
      if (p.has('shipmentId')) alerts = alerts.filter((a) => a.shipmentId === p.get('shipmentId'))
      if (p.get('unacknowledged') === 'true') alerts = alerts.filter((a) => !a.acknowledgedAt)
      return alerts as T
    }
    case 'readings': {
      // Only SHIP-0005 has mock readings (10 min either side of its reconnect).
      const shipmentId = p.get('shipmentId')
      let readings = shipmentId ? await load<Reading[]>(`readings-${shipmentId}`) : []
      const from = p.get('from'), to = p.get('to'), limit = p.get('limit')
      const ms = (t: string) => new Date(t).getTime()
      if (from) readings = readings.filter((r) => ms(r.eventTime) >= ms(from))
      if (to) readings = readings.filter((r) => ms(r.eventTime) < ms(to))
      if (limit) readings = readings.slice(0, Number(limit))
      return readings as T
    }
  }
  throw new Error(`404 Not Found (mock: ${path})`)
}
