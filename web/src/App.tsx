import { useEffect, useState } from 'react'
import { NavLink, Route, Routes } from 'react-router-dom'
import Trucks from './pages/Trucks'
import Shipments from './pages/Shipments'
import ShipmentDetail from './pages/ShipmentDetail'
import NewShipment from './pages/NewShipment'
import Alerts from './pages/Alerts'
import { api, usingMocks } from './api/client'
import { ALERTS_CHANGED } from './components/AlertList'
import { useLive, useLiveStatus } from './api/live'

const ALERT_POLL_MS = 30_000

/** Unacknowledged warning and critical alerts, for the nav badge (null until loaded). */
function useOpenAlertCount() {
  const [count, setCount] = useState<number | null>(null)
  useEffect(() => {
    let cancelled = false
    let timer: ReturnType<typeof setTimeout> | undefined
    const poll = async () => {
      clearTimeout(timer)
      try {
        const open = await api.alerts({ unacknowledged: true, limit: 500 })
        if (!cancelled) setCount(open.filter((a) => a.severity !== 'info').length)
      } catch { /* the badge just doesn't update */ }
      if (!cancelled) timer = setTimeout(poll, ALERT_POLL_MS)
    }
    poll()
    window.addEventListener(ALERTS_CHANGED, poll)
    return () => {
      cancelled = true
      clearTimeout(timer)
      window.removeEventListener(ALERTS_CHANGED, poll)
    }
  }, [])
  return count
}

const liveLabel = {
  off: null,
  connecting: { text: 'Connecting…', className: 'live-flag' },
  live: { text: 'Live', className: 'live-flag on' },
  reconnecting: { text: 'Reconnecting…', className: 'live-flag' },
} as const

/** Live (pushed updates) or reconnecting (pages fall back to polling meanwhile). */
function LiveIndicator() {
  const label = liveLabel[useLiveStatus()]
  if (!label) return null
  return (
    <span className={label.className} title="Updates are pushed from the server as data arrives. Pages also refresh on their own.">
      {label.text}
    </span>
  )
}

export default function App() {
  const openAlerts = useOpenAlertCount()
  const alertsChanged = () => window.dispatchEvent(new Event(ALERTS_CHANGED))
  useLive('alerts', alertsChanged)
  useLive('resync', alertsChanged)
  return (
    <div className="app">
      <header className="topbar">
        <span className="brand">WVICBA Cold-Chain Monitor</span>
        <nav>
          <NavLink to="/" end>Trucks</NavLink>
          <NavLink to="/shipments">Shipments</NavLink>
          <NavLink to="/alerts">
            Alerts
            {!!openAlerts && (
              <span className="nav-count" title="Unacknowledged warning and critical alerts">
                {openAlerts}
              </span>
            )}
          </NavLink>
        </nav>
        {!usingMocks && <LiveIndicator />}
        {usingMocks && (
          <span className="mock-flag" title="npm run dev:mock: data comes from src/mocks, not Cargo.Api">
            Mock data
          </span>
        )}
      </header>
      <main>
        <Routes>
          <Route path="/" element={<Trucks />} />
          <Route path="/shipments" element={<Shipments />} />
          <Route path="/shipments/new" element={<NewShipment />} />
          <Route path="/alerts" element={<Alerts />} />
          <Route path="/shipments/:id" element={<ShipmentDetail />} />
        </Routes>
      </main>
    </div>
  )
}
