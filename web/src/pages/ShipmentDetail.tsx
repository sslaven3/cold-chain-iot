import { useEffect, useState } from 'react'
import { Link, useLocation, useParams } from 'react-router-dom'
import {
  api, ApiError, saveWriteKey, savedWriteKey, usingMocks,
  type Alert, type CoverageGap, type Excursion, type ShipmentDetail as Detail, type Timeline,
} from '../api/client'
import AlertList from '../components/AlertList'
import ReviewCard from '../components/ReviewCard'
import { useLive } from '../api/live'
import { FlagChips, ReviewBadge, VerdictBadge } from '../components/Badges'
import TimelineChart from '../components/TimelineChart'
import { between, deltaCToF, fmtDateTime, fmtTemp, statusLabel, tzLabel, shownFlags } from '../format'
import { noDataPeriods } from '../timeline'

// While a shipment is in transit, new readings keep arriving.
const REFRESH_MS = 30_000

async function load(id: string): Promise<{ shipment: Detail; timeline: Timeline }> {
  // The server builds the timeline (bands and a 1-minute series), so the page no longer
  // downloads every reading of the trip. Mock mode answers from src/mocks/timeline-*.json.
  const [shipment, timeline] = await Promise.all([api.shipment(id), api.timeline(id)])
  return { shipment, timeline }
}

const peak = (e: Excursion) =>
  e.excursionType === 'light' ? `${e.peakValue} lux`
    : e.excursionType === 'shock' ? `${e.peakValue} g`
      : fmtTemp(e.peakValue)

export default function ShipmentDetail() {
  const { id = '' } = useParams()
  // Set by the New shipment page when the shipment was created but couldn't depart.
  const notice = (useLocation().state as { notice?: string } | null)?.notice
  const [data, setData] = useState<{ shipment: Detail; timeline: Timeline } | null>(null)
  const [error, setError] = useState<string | null>(null)
  // Bumped after depart or arrive, to reload the shipment and its timeline.
  const [version, setVersion] = useState(0)
  const reload = () => setVersion((v) => v + 1)
  const shipment = data?.shipment
  useLive('shipments', (e) => { if (e.shipmentIds.includes(id)) reload() }, 1000)
  useLive('alerts', (e) => { if (e.alerts.some((a) => a.shipmentId === id)) reload() }, 1000)
  // A reload is the shipment plus its server-built timeline, so new readings can refresh
  // it every few seconds.
  useLive('readings', (e) => {
    if (shipment?.status === 'in_transit' && e.truckIds.includes(shipment.truckId)) reload()
  }, 5_000)
  useLive('resync', reload)

  useEffect(() => {
    let cancelled = false
    let timer: ReturnType<typeof setTimeout> | undefined
    setError(null)
    const refresh = () =>
      load(id)
        .then((d) => {
          if (cancelled) return
          setData(d)
          setError(null)
          if (d.shipment.status === 'in_transit') timer = setTimeout(refresh, REFRESH_MS)
        })
        .catch((e: Error) => { if (!cancelled) setError(e.message) })
    refresh()
    return () => { cancelled = true; clearTimeout(timer) }
  }, [id, version])

  if (error && !data) return <section><Back /><p className="error">Couldn't load {id}: {error}</p></section>
  // A reload after depart or arrive keeps showing the old data; another shipment doesn't.
  if (!data || data.shipment.shipmentId !== id) return <section><Back /><p className="muted">Loading {id}…</p></section>

  const { shipment: s, timeline } = data
  const noData = noDataPeriods(timeline)
  // EDT or EST as of this trip, not as of today
  const tz = tzLabel(s.departedAt ?? undefined)

  return (
    <section className="detail">
      <Back />
      {error && <p className="error">Refresh failed: {error}. Showing the last data loaded.</p>}
      <header className="detail-head">
        <div>
          <h1>{s.beerName} <span className="muted">{s.shipmentId}</span></h1>
          <p className="sub">{s.brewer} · batch {s.batchId} · {s.containerType}</p>
        </div>
        <div className="verdict-block">
          <VerdictBadge verdict={s.verdict} />
          <FlagChips flags={shownFlags(s.flagTypes, s.excursions.map((e) => e.excursionType))} />
          {s.reviewOutcome && <><span className="sub">Review:</span> <ReviewBadge outcome={s.reviewOutcome} /></>}
        </div>
      </header>

      <dl className="facts">
        <div><dt>Route</dt><dd>{s.origin.name} → {s.destination.name}</dd></div>
        <div>
          <dt>Truck</dt>
          <dd>{s.truckId} · {s.carrierName}{s.refrigerated && <span className="chip reefer">reefer</span>}</dd>
        </div>
        <div><dt>Departed ({tz})</dt><dd>{fmtDateTime(s.departedAt)}</dd></div>
        <div>
          <dt>{s.status === 'arrived' ? `Arrived (${tz})` : 'Status'}</dt>
          <dd>{s.status === 'arrived' ? fmtDateTime(s.arrivedAt) : statusLabel[s.status]}</dd>
        </div>
        <div>
          <dt>Limits ({s.profile.name})</dt>
          <dd>
            {fmtTemp(s.profile.minTempC)} to {fmtTemp(s.profile.maxTempC)}
            {s.profile.maxLightLux != null && `, light ≤ ${s.profile.maxLightLux} lux`}
            {s.profile.maxShockG != null && `, shock ≤ ${s.profile.maxShockG} g`}
          </dd>
        </div>
      </dl>

      {notice && s.status === 'scheduled' && <p className="error" role="alert">{notice}</p>}
      {s.status !== 'arrived' && !usingMocks && (
        <LifecycleActions shipment={s} onChanged={() => setVersion((v) => v + 1)} />
      )}

      <div className="card">
        <h2>Timeline</h2>
        <TimelineChart timeline={timeline} profile={s.profile} excursions={s.excursions}
          gaps={s.coverageGaps} inTransit={s.status === 'in_transit'} />
      </div>

      <div className="card">
        <h2>Excursions</h2>
        {s.excursions.length === 0 ? <p className="muted">None found.</p> : (
          <div className="table-wrap">
            <table className="data">
              <thead>
                <tr>
                  <th>Type</th><th>Started ({tz})</th><th>Lasted</th><th>Peak</th><th>Degree-min</th>
                  <th>Found</th><th>Data complete</th>
                </tr>
              </thead>
              <tbody>
                {s.excursions.map((e) => (
                  <tr key={e.id}>
                    <td><FlagChips flags={[e.excursionType]} /></td>
                    <td className="nowrap">{fmtDateTime(e.startedAt)}</td>
                    <td className="nowrap">{e.endedAt ? between(e.startedAt, e.endedAt) : 'ongoing'}</td>
                    <td className="nowrap">{peak(e)}</td>
                    <td className="nowrap">
                      {e.degreeMinutes == null ? '—' : `${deltaCToF(e.degreeMinutes).toFixed(0)} °F·min`}
                    </td>
                    <td>
                      {e.detection === 'retroactive'
                        ? <span className="chip retro" title="Found only after buffered readings arrived">retroactive</span>
                        : <span className="chip">live</span>}
                      <div className="sub">{between(e.startedAt, e.detectedAt)} after it started</div>
                    </td>
                    <td>{e.dataCompletenessPct}%</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </div>

      <ReviewCard shipment={s} onReviewed={() => setVersion((v) => v + 1)} />

      <ShipmentAlerts shipmentId={s.shipmentId} version={version} />

      <div className="card">
        <h2>Sequence gaps</h2>
        <p className="sub">
          Messages missing by sequence number: open while missing, backfilled when the truck
          replayed them late, lost if they never arrived.
        </p>
        {s.coverageGaps.length === 0
          ? <p className="muted">{s.status === 'scheduled' ? 'Not departed yet.' : 'None: every message arrived.'}</p>
          : (
            <ul className="plain">
              {s.coverageGaps.map((g) => (
                <li key={g.id}>
                  <span className={`chip gap-${g.state}`}>{gapLabel[g.state]}</span>{' '}
                  seq {g.seqFrom}–{g.seqTo} ({g.seqTo - g.seqFrom + 1} messages),{' '}
                  {fmtDateTime(g.gapStartTime)} – {g.gapEndTime ? fmtDateTime(g.gapEndTime) : 'now'}
                  <div className="sub">
                    Found {fmtDateTime(g.detectedAt)}
                    {g.resolvedAt && `, ${g.state === 'lost' ? 'given up' : 'filled'} ${fmtDateTime(g.resolvedAt)}`}
                    {' '}· boot {g.bootId}
                  </div>
                </li>
              ))}
            </ul>
          )}
      </div>

      <div className="card">
        <h2>No Data periods</h2>
        {timeline.from == null ? <p className="muted">Not departed yet.</p>
          : noData.length === 0 ? <p className="muted">Readings cover every {timeline.bucketMinutes}-minute period.</p> : (
            <ul className="plain">
              {noData.map((g) => (
                <li key={g.start}>
                  <span className="chip gap-lost">No Data</span>{' '}
                  {fmtDateTime(g.start)} – {fmtDateTime(g.end)} ({between(g.start, g.end)})
                  <div className="sub">No readings stored for this period, so it is not counted as safe.</div>
                </li>
              ))}
            </ul>
          )}
      </div>
    </section>
  )
}

/** This shipment's alerts, reloaded whenever the shipment is. */
function ShipmentAlerts({ shipmentId, version }: { shipmentId: string; version: number }) {
  const [alerts, setAlerts] = useState<Alert[] | null>(null)
  const [error, setError] = useState<string | null>(null)

  useEffect(() => {
    let cancelled = false
    api.alerts({ shipmentId })
      .then((list) => { if (!cancelled) { setAlerts(list); setError(null) } })
      .catch((e: Error) => { if (!cancelled) setError(e.message) })
    return () => { cancelled = true }
  }, [shipmentId, version])

  return (
    <div className="card">
      <h2>Alerts</h2>
      {error && <p className="error">Couldn't load alerts: {error}</p>}
      {!alerts && !error && <p className="muted">Loading…</p>}
      {alerts && (
        <AlertList alerts={alerts} showShipment={false}
          onAcknowledged={(u) => setAlerts((l) => (l ?? []).map((a) => (a.id === u.id ? u : a)))} />
      )}
    </div>
  )
}

/** Depart or arrive the shipment now. The API needs the write key (X-Api-Key). */
function LifecycleActions({ shipment, onChanged }: { shipment: Detail; onChanged: () => void }) {
  const [writeKey, setWriteKey] = useState(savedWriteKey)
  const [askKey, setAskKey] = useState(() => !savedWriteKey())
  const [busy, setBusy] = useState(false)
  const [message, setMessage] = useState<string | null>(null)
  const departing = shipment.status === 'scheduled'

  async function act() {
    setBusy(true)
    setMessage(null)
    saveWriteKey(writeKey.trim())
    try {
      if (departing) await api.depart(shipment.shipmentId)
      else await api.arrive(shipment.shipmentId)
      onChanged()
    } catch (err) {
      setMessage((err as Error).message)
      if (err instanceof ApiError && err.status === 401) setAskKey(true)
    } finally {
      setBusy(false)
    }
  }

  return (
    <div className="actions">
      {askKey && (
        <input type="password" autoComplete="off" placeholder="API write key" aria-label="API write key"
          value={writeKey} onChange={(e) => setWriteKey(e.target.value)} />
      )}
      <button type="button" className="primary" disabled={busy || !writeKey.trim()} onClick={act}>
        {busy ? 'Saving…' : departing ? 'Depart now' : 'Arrive now'}
      </button>
      <span className="sub">
        {departing
          ? `Starts the trip: readings from ${shipment.truckId} count from now.`
          : 'Ends the trip. The verdict is final once the processor checks it.'}
      </span>
      {message && <p className="error" role="alert">{message}</p>}
    </div>
  )
}

const gapLabel: Record<CoverageGap['state'], string> = {
  open: 'missing',
  backfilled: 'arrived late',
  lost: 'lost',
}

const Back = () => <p><Link to="/shipments">← All shipments</Link></p>
