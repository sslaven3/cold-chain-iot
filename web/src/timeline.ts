// Helpers for the shipment timeline. The timeline itself comes from
// GET /api/shipments/{id}/timeline (TimelineBuilder in Cargo.Data), which applies the
// rules in contracts/api-draft.md ("Timeline rules") on the server.

import type { Timeline } from './api/client'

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
