import { useEffect, useState } from 'react'
import { Link } from 'react-router-dom'
import { api, type Reading, type ShipmentSummary, type Truck } from '../api/client'
import { fmtDateTime, fmtDuration, fmtTemp, tzLabel } from '../format'

const REFRESH_MS = 10_000
// Trucks report every 10 s, so 30 s without a new reading means something is wrong.
const SILENT_AFTER_MS = 30_000

interface Row {
  truck: Truck
  latest: Reading | null
  shipment: ShipmentSummary | null
}

type Status = { label: string; className: string; detail: string }

// "Never a false safe": only a truck that reported in the last 30 s is green.
function status(latest: Reading | null, now: number): Status {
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

const warmest = (r: Reading) => {
  const temps = r.cargoTempC.filter((t): t is number => t != null)
  return temps.length ? Math.max(...temps) : null
}

async function load(): Promise<Row[]> {
  const [trucks, shipments] = await Promise.all([
    api.trucks(),
    // The shipment list is optional here: the truck table still works without it.
    api.shipments().catch(() => [] as ShipmentSummary[]),
  ])
  const latest = await Promise.all(trucks.map((t) => api.latestReading(t.truckId).catch(() => null)))
  return trucks
    .map((truck, i) => ({
      truck,
      latest: latest[i],
      shipment: shipments.find((s) => s.truckId === truck.truckId && s.status === 'in_transit') ?? null,
    }))
    .sort((a, b) => a.truck.truckId.localeCompare(b.truck.truckId))
}

export default function Trucks() {
  const [rows, setRows] = useState<Row[] | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [now, setNow] = useState(() => Date.now())

  useEffect(() => {
    let cancelled = false
    let timer: ReturnType<typeof setTimeout> | undefined
    const refresh = () =>
      load()
        .then((r) => { if (!cancelled) { setRows(r); setNow(Date.now()); setError(null) } })
        .catch((e: Error) => { if (!cancelled) setError(e.message) })
        .finally(() => { if (!cancelled) timer = setTimeout(refresh, REFRESH_MS) })
    refresh()
    return () => { cancelled = true; clearTimeout(timer) }
  }, [])

  const withData = rows?.filter((r) => r.latest) ?? []
  const reporting = rows?.filter((r) => status(r.latest, now).label === 'Reporting').length ?? 0

  return (
    <section>
      <h1>Trucks</h1>
      {error && <p className="error">Couldn't load trucks: {error}</p>}
      {!rows && !error && <p className="muted">Loading…</p>}

      {rows && (
        <>
          <p className="muted">
            {reporting} of {rows.length} trucks reporting · {withData.length} have sent data ·
            updates every {REFRESH_MS / 1000} s
          </p>
          <div className="table-wrap">
            <table className="data">
              <thead>
                <tr>
                  <th>Truck</th>
                  <th>Status</th>
                  <th>Last reading ({tzLabel()})</th>
                  <th>Cargo, warmest probe</th>
                  <th>Signal</th>
                  <th>Shipment</th>
                </tr>
              </thead>
              <tbody>
                {rows.map(({ truck, latest, shipment }) => {
                  const st = status(latest, now)
                  return (
                    <tr key={truck.truckId}>
                      <td className="nowrap">
                        {truck.truckId}
                        {truck.refrigerated && <span className="chip reefer">reefer</span>}
                        {truck.label && <div className="sub">{truck.label}</div>}
                      </td>
                      <td>
                        <span className={st.className}>{st.label}</span>
                        <div className="sub">{st.detail}</div>
                      </td>
                      <td className="nowrap">
                        {fmtDateTime(latest?.eventTime)}
                        {latest && <div className="sub">received {fmtDateTime(latest.receivedAt)}</div>}
                      </td>
                      <td className="nowrap">{latest ? fmtTemp(warmest(latest)) : '—'}</td>
                      <td className="nowrap">
                        {!latest ? '—' : latest.rssiDbm == null ? 'No signal' : `${latest.rssiDbm} dBm`}
                      </td>
                      <td className="nowrap">
                        {shipment
                          ? <Link to={`/shipments/${shipment.shipmentId}`}>{shipment.shipmentId}</Link>
                          : <span className="muted">—</span>}
                      </td>
                    </tr>
                  )
                })}
              </tbody>
            </table>
          </div>
        </>
      )}
    </section>
  )
}
