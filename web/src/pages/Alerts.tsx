import { useEffect, useMemo, useState } from 'react'
import { api, type Alert } from '../api/client'
import { useLive } from '../api/live'
import AlertList from '../components/AlertList'

// New alerts arrive as the processor evaluates readings.
const REFRESH_MS = 30_000
const LIMIT = 200

type Show = 'open' | 'all'

// Alert feed: excursions (live or retroactive) and verdict changes from the processor,
// plus the seed's coverage-gap and offline alerts.
export default function Alerts() {
  const [alerts, setAlerts] = useState<Alert[] | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [show, setShow] = useState<Show>('open')
  const [type, setType] = useState<Alert['alertType'] | ''>('')
  // Bumped by live events to reload right away instead of at the next poll.
  const [reloadKey, setReloadKey] = useState(0)
  const reload = () => setReloadKey((k) => k + 1)
  useLive('alerts', reload, 500)
  useLive('resync', reload)

  useEffect(() => {
    let cancelled = false
    let timer: ReturnType<typeof setTimeout> | undefined
    const refresh = async () => {
      try {
        const list = await api.alerts({ unacknowledged: show === 'open' ? true : undefined, limit: LIMIT })
        if (cancelled) return
        setAlerts(list)
        setError(null)
      } catch (e) {
        if (!cancelled) setError((e as Error).message)
      }
      if (!cancelled) timer = setTimeout(refresh, REFRESH_MS)
    }
    refresh()
    return () => { cancelled = true; clearTimeout(timer) }
  }, [show, reloadKey])

  const rows = useMemo(
    () => (alerts ?? []).filter((a) => !type || a.alertType === type),
    [alerts, type],
  )

  // An acknowledged alert leaves the "open" view right away.
  const acknowledged = (updated: Alert) =>
    setAlerts((list) => (list ?? [])
      .map((a) => (a.id === updated.id ? updated : a))
      .filter((a) => show === 'all' || !a.acknowledgedAt))

  return (
    <section>
      <h1>Alerts</h1>
      <p className="sub">
        Raised by the processor when it finds an excursion or a shipment's verdict changes.
        Retroactive means it was found only after a truck replayed readings it saved while offline.
      </p>

      <div className="filters">
        <select value={show} onChange={(e) => setShow(e.target.value as Show)} aria-label="Show">
          <option value="open">Unacknowledged</option>
          <option value="all">All alerts</option>
        </select>
        <select value={type} onChange={(e) => setType(e.target.value as Alert['alertType'] | '')}
          aria-label="Type">
          <option value="">All types</option>
          <option value="excursion">Excursions</option>
          <option value="verdict_changed">Verdict changes</option>
          <option value="coverage_gap">Coverage gaps</option>
          <option value="offline">Offline</option>
        </select>
      </div>

      {error && (
        <p className="error">
          {alerts ? `Refresh failed: ${error}. Showing the last data loaded.` : `Couldn't load alerts: ${error}`}
        </p>
      )}
      {!alerts && !error && <p className="muted">Loading…</p>}
      {alerts && (
        <div className="card">
          <AlertList alerts={rows} onAcknowledged={acknowledged} />
          {alerts.length === LIMIT && <p className="sub">Showing the newest {LIMIT}.</p>}
        </div>
      )}
    </section>
  )
}
