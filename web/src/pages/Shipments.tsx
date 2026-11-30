import { useEffect, useMemo, useState } from 'react'
import { Link, useNavigate } from 'react-router-dom'
import { api, type ShipmentSummary, type Verdict } from '../api/client'
import { FlagChips, ReviewBadge, VerdictBadge } from '../components/Badges'
import { useLive } from '../api/live'
import { fmtDateTime, statusLabel } from '../format'

const VERDICTS: Verdict[] = [
  'Flagged', 'Flagged + Incomplete', 'Incomplete / Unable to Verify', 'Not Flagged', 'Pending',
]

type ReviewFilter = '' | 'needed' | 'reviewed'

/** Arrived, flagged or unverifiable, and nobody has reviewed it yet. */
const needsReview = (s: ShipmentSummary) =>
  s.status === 'arrived' && !s.reviewOutcome && s.verdict !== 'Not Flagged' && s.verdict !== 'Pending'

// In-transit shipments gain readings and excursions while the list is open.
const REFRESH_MS = 30_000

// Filterable list, as in the SENG564 audit dashboard.
export default function Shipments() {
  const navigate = useNavigate()
  const [shipments, setShipments] = useState<ShipmentSummary[] | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [search, setSearch] = useState('')
  const [verdict, setVerdict] = useState<Verdict | ''>('')
  const [carrier, setCarrier] = useState('')
  const [review, setReview] = useState<ReviewFilter>('')
  // Verdicts, trip times, reviews (shipments) and excursion counts (alerts) change live.
  const [reloadKey, setReloadKey] = useState(0)
  const reload = () => setReloadKey((k) => k + 1)
  useLive('shipments', reload, 1000)
  useLive('alerts', reload, 1000)
  useLive('resync', reload)

  useEffect(() => {
    let cancelled = false
    let timer: ReturnType<typeof setTimeout> | undefined
    const refresh = async () => {
      try {
        const list = await api.shipments()
        if (cancelled) return
        setShipments(list)
        setError(null)
      } catch (e) {
        if (!cancelled) setError((e as Error).message)
      }
      if (!cancelled) timer = setTimeout(refresh, REFRESH_MS)
    }
    refresh()
    return () => { cancelled = true; clearTimeout(timer) }
  }, [reloadKey])

  const carriers = useMemo(
    () => [...new Map((shipments ?? []).map((s) => [s.carrierId, s.carrierName])).entries()]
      .sort((a, b) => a[1].localeCompare(b[1])),
    [shipments],
  )

  const counts = useMemo(() => {
    const c = new Map<Verdict, number>()
    for (const s of shipments ?? []) c.set(s.verdict, (c.get(s.verdict) ?? 0) + 1)
    return c
  }, [shipments])

  const rows = useMemo(() => {
    const needle = search.trim().toLowerCase()
    return (shipments ?? []).filter((s) =>
      (!verdict || s.verdict === verdict) &&
      (!carrier || s.carrierId === carrier) &&
      (!review || (review === 'needed' ? needsReview(s) : !!s.reviewOutcome)) &&
      (!needle || [s.shipmentId, s.batchId, s.beerName, s.brewer, s.truckId,
        s.origin.name, s.destination.name].some((f) => f.toLowerCase().includes(needle))))
  }, [shipments, search, verdict, carrier, review])

  return (
    <section>
      <div className="page-head">
        <h1>Shipments</h1>
        <Link to="/shipments/new" className="button primary">New shipment</Link>
      </div>

      {error && (
        <p className="error">
          {shipments ? `Refresh failed: ${error}. Showing the last data loaded.` : `Couldn't load shipments: ${error}`}
        </p>
      )}
      {!shipments && !error && <p className="muted">Loading…</p>}

      {shipments && (
        <>
          <div className="verdict-summary" role="group" aria-label="Filter by verdict">
            {VERDICTS.filter((v) => counts.get(v)).map((v) => (
              <button key={v} type="button" aria-pressed={verdict === v}
                className={verdict === v ? 'summary-btn active' : 'summary-btn'}
                onClick={() => setVerdict(verdict === v ? '' : v)}>
                <VerdictBadge verdict={v} /> <strong>{counts.get(v)}</strong>
              </button>
            ))}
          </div>

          <div className="filters">
            <input type="search" placeholder="Search beer, brewer, batch, truck, city…"
              value={search} onChange={(e) => setSearch(e.target.value)} aria-label="Search" />
            <select value={verdict} onChange={(e) => setVerdict(e.target.value as Verdict | '')}
              aria-label="Verdict">
              <option value="">All verdicts</option>
              {VERDICTS.map((v) => <option key={v} value={v}>{v}</option>)}
            </select>
            <select value={carrier} onChange={(e) => setCarrier(e.target.value)} aria-label="Carrier">
              <option value="">All carriers</option>
              {carriers.map(([id, name]) => <option key={id} value={id}>{name}</option>)}
            </select>
            <select value={review} onChange={(e) => setReview(e.target.value as ReviewFilter)} aria-label="Review">
              <option value="">All reviews</option>
              <option value="needed">
                Needs review ({(shipments ?? []).filter(needsReview).length})
              </option>
              <option value="reviewed">Reviewed</option>
            </select>
          </div>

          <div className="table-wrap">
            <table className="data shipments-table">
              <thead>
                <tr>
                  <th>Shipment</th>
                  <th>Beer</th>
                  <th>Route</th>
                  <th>Truck</th>
                  <th>Departed (ET)</th>
                  <th>Status</th>
                  <th>Excursions</th>
                  <th>Verdict</th>
                  <th>Flags</th>
                  <th>Review</th>
                </tr>
              </thead>
              <tbody>
                {rows.map((s) => (
                  <tr key={s.shipmentId} className="clickable"
                    onClick={() => navigate(`/shipments/${s.shipmentId}`)}>
                    <td className="nowrap">
                      <Link to={`/shipments/${s.shipmentId}`} onClick={(e) => e.stopPropagation()}>
                        {s.shipmentId}
                      </Link>
                      <div className="sub">{s.batchId}</div>
                    </td>
                    <td>
                      {s.beerName}
                      <div className="sub">{s.brewer} · {s.containerType}</div>
                    </td>
                    <td>{s.origin.name} → {s.destination.name}</td>
                    <td>
                      {s.truckId}
                      {s.refrigerated && <span className="chip reefer">reefer</span>}
                      <div className="sub">{s.carrierName}</div>
                    </td>
                    <td className="nowrap">{fmtDateTime(s.departedAt)}</td>
                    <td className="nowrap">{statusLabel[s.status]}</td>
                    <td>{s.status === 'scheduled' ? <span className="muted">—</span> : s.excursionCount}</td>
                    <td><VerdictBadge verdict={s.verdict} /></td>
                    <td><FlagChips flags={s.flagTypes} /></td>
                    <td>
                      {s.reviewOutcome ? <ReviewBadge outcome={s.reviewOutcome} />
                        : needsReview(s) ? <span className="chip gap-open">needs review</span>
                        : <span className="muted">—</span>}
                    </td>
                  </tr>
                ))}
                {rows.length === 0 && (
                  <tr><td colSpan={10} className="muted">No shipments match these filters.</td></tr>
                )}
              </tbody>
            </table>
          </div>
        </>
      )}
    </section>
  )
}
