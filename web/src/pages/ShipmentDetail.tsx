import { useEffect, useState } from 'react'
import { Link, useParams } from 'react-router-dom'
import { api, type Alert, type ShipmentDetail as Detail, type Timeline } from '../api/client'
import { FlagChips, VerdictBadge } from '../components/Badges'
import TimelineChart from '../components/TimelineChart'
import { between, fmtDateTime, statusLabel, tzLabel } from '../format'

// TODO (Nov 18): incident replay, review form, CSV/PDF export.
export default function ShipmentDetail() {
  const { id = '' } = useParams()
  const [data, setData] = useState<{ shipment: Detail; timeline: Timeline; alerts: Alert[] } | null>(null)
  const [error, setError] = useState<string | null>(null)

  useEffect(() => {
    setData(null)
    setError(null)
    Promise.all([api.shipment(id), api.timeline(id), api.alerts({ shipmentId: id })])
      .then(([shipment, timeline, alerts]) => setData({ shipment, timeline, alerts }))
      .catch((e: Error) => setError(e.message))
  }, [id])

  if (error) return <section><Back /><p className="error">Couldn't load {id}: {error}</p></section>
  if (!data) return <section><Back /><p className="muted">Loading {id}…</p></section>

  const { shipment: s, timeline, alerts } = data
  const unit = (type: string) => (type === 'light' ? ' lux' : type === 'shock' ? ' g' : ' °C')

  return (
    <section className="detail">
      <Back />
      <header className="detail-head">
        <div>
          <h1>{s.beerName} <span className="muted">{s.shipmentId}</span></h1>
          <p className="sub">{s.brewer} · batch {s.batchId} · {s.containerType}</p>
        </div>
        <div className="verdict-block">
          <VerdictBadge verdict={s.verdict} />
          <FlagChips flags={s.flagTypes} />
          {s.reviewOutcome && <span className="sub">Review: {s.reviewOutcome}</span>}
        </div>
      </header>

      <dl className="facts">
        <div><dt>Route</dt><dd>{s.origin.name} → {s.destination.name}</dd></div>
        <div>
          <dt>Truck</dt>
          <dd>{s.truckId} · {s.carrierName}{s.refrigerated && <span className="chip reefer">reefer</span>}</dd>
        </div>
        <div><dt>Departed ({tzLabel()})</dt><dd>{fmtDateTime(s.departedAt)}</dd></div>
        <div>
          <dt>{s.status === 'arrived' ? `Arrived (${tzLabel()})` : 'Status'}</dt>
          <dd>{s.status === 'arrived' ? fmtDateTime(s.arrivedAt) : statusLabel[s.status]}</dd>
        </div>
        <div>
          <dt>Limits ({s.profile.name})</dt>
          <dd>
            {s.profile.minTempC}–{s.profile.maxTempC} °C, {s.profile.allowedMinutesOut} min allowed outside
            {s.profile.maxLightLux != null && `, light ≤ ${s.profile.maxLightLux} lux`}
            {s.profile.maxShockG != null && `, shock ≤ ${s.profile.maxShockG} g`}
          </dd>
        </div>
      </dl>

      <div className="card">
        <h2>Timeline</h2>
        <TimelineChart timeline={timeline} profile={s.profile} excursions={s.excursions}
          gaps={s.coverageGaps} inTransit={s.status === 'in_transit'} />
      </div>

      <div className="card">
        <h2>Excursions</h2>
        {s.excursions.length === 0 ? <p className="muted">None.</p> : (
          <div className="table-wrap">
            <table className="data">
              <thead>
                <tr>
                  <th>Type</th><th>Started</th><th>Lasted</th><th>Peak</th><th>Degree-min</th>
                  <th>Found</th><th>Data complete</th>
                </tr>
              </thead>
              <tbody>
                {s.excursions.map((e) => (
                  <tr key={e.id}>
                    <td><FlagChips flags={[e.excursionType]} /></td>
                    <td className="nowrap">{fmtDateTime(e.startedAt)}</td>
                    <td className="nowrap">{e.endedAt ? between(e.startedAt, e.endedAt) : 'ongoing'}</td>
                    <td className="nowrap">{e.peakValue}{unit(e.excursionType)}</td>
                    <td>{e.degreeMinutes ?? '—'}</td>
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

      <div className="two-col">
        <div className="card">
          <h2>Coverage gaps</h2>
          {s.coverageGaps.length === 0 ? <p className="muted">No missing readings.</p> : (
            <ul className="plain">
              {s.coverageGaps.map((g) => (
                <li key={g.id}>
                  <span className={`chip gap-${g.state}`}>{g.state}</span>{' '}
                  {fmtDateTime(g.gapStartTime)}
                  {g.gapEndTime && <> – {fmtDateTime(g.gapEndTime)} ({between(g.gapStartTime, g.gapEndTime)})</>}
                  <div className="sub">
                    seq {g.seqFrom}–{g.seqTo} ({g.seqTo - g.seqFrom + 1} messages)
                    {g.state === 'lost' && ' never arrived, so the verdict is Incomplete'}
                  </div>
                </li>
              ))}
            </ul>
          )}
        </div>

        <div className="card">
          <h2>Alerts</h2>
          {alerts.length === 0 ? <p className="muted">None.</p> : (
            <ul className="plain">
              {alerts.map((a) => (
                <li key={a.id}>
                  <span className={`chip sev-${a.severity}`}>{a.severity}</span>{' '}
                  {a.retroactive && <span className="chip retro">retroactive</span>}{' '}
                  {a.message}
                  <div className="sub">
                    {fmtDateTime(a.raisedAt)}
                    {a.acknowledgedAt ? ` · acknowledged by ${a.acknowledgedBy}` : ' · not acknowledged'}
                  </div>
                </li>
              ))}
            </ul>
          )}
        </div>
      </div>

      <div className="card">
        <h2>Reviews</h2>
        {s.reviews.length === 0 ? <p className="muted">Not reviewed yet.</p> : (
          <ul className="plain">
            {s.reviews.map((r) => (
              <li key={r.id}>
                <strong>{r.outcome}</strong> by {r.reviewer}
                <span className="sub"> · {fmtDateTime(r.createdAt)}</span>
                {r.notes && <div>{r.notes}</div>}
              </li>
            ))}
          </ul>
        )}
      </div>
    </section>
  )
}

const Back = () => <p><Link to="/shipments">← All shipments</Link></p>
