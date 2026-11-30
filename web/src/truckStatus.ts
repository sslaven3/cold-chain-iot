import type { Reading, ShipmentSummary, Truck } from './api/client'
import { fmtDuration } from './format'

// Truck status, shared by the Trucks table and the fleet map so they always agree.
// Trucks report every 10 s, so 30 s without a new reading means something is wrong.
export const SILENT_AFTER_MS = 30_000

export interface Row {
  truck: Truck
  latest: Reading | null
  shipment: ShipmentSummary | null
}

export type Status = { label: string; className: string; detail: string }

// "Never a false safe": only a truck that reported in the last 30 s is green.
export function status(latest: Reading | null, now: number): Status {
  if (!latest) return { label: 'No data', className: 'badge neutral', detail: 'Has never reported' }
  const quiet = now - Date.parse(latest.receivedAt)
  if (quiet > SILENT_AFTER_MS) {
    return { label: 'Silent', className: 'badge warn', detail: `No reading for ${fmtDuration(quiet)}` }
  }
  if (latest.buffered || (latest.bufferDepth ?? 0) > 0) {
    return {
      label: 'Catching up', className: 'badge warn',
      detail: `Sending saved readings${latest.bufferDepth ? `, ${latest.bufferDepth} left` : ''}`,
    }
  }
  return { label: 'Reporting', className: 'badge ok', detail: 'Live' }
}

export const warmest = (r: Reading) => {
  const temps = r.cargoTempC.filter((t): t is number => t != null)
  return temps.length ? Math.max(...temps) : null
}
