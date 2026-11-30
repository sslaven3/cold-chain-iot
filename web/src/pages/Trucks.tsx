import { useEffect, useState } from 'react'
import { Link } from 'react-router-dom'
import { api, type ShipmentSummary } from '../api/client'
import { fmtDateTime, fmtTemp, tzLabel } from '../format'
import { status, warmest, type Row } from '../truckStatus'
import TruckMap from '../components/TruckMap'
import { useLive } from '../api/live'

const REFRESH_MS = 10_000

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
  // New readings arrive about every second across the fleet; reloading every truck's
  // latest reading at most every 3 s keeps the page live without hammering the API.
  const [reloadKey, setReloadKey] = useState(0)
  const reload = () => setReloadKey((k) => k + 1)
  useLive('readings', reload, 3000)
  useLive('shipments', reload, 3000)
  useLive('resync', reload)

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
  }, [reloadKey])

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
          <TruckMap rows={rows} now={now} />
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
