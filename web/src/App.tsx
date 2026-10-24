import { NavLink, Route, Routes } from 'react-router-dom'
import FleetMap from './pages/FleetMap'
import Shipments from './pages/Shipments'
import ShipmentDetail from './pages/ShipmentDetail'
import Alerts from './pages/Alerts'
import { usingMocks } from './api/client'

export default function App() {
  return (
    <div className="app">
      <header className="topbar">
        <span className="brand">WVICBA Cold-Chain Monitor</span>
        <nav>
          <NavLink to="/" end>Fleet</NavLink>
          <NavLink to="/shipments">Shipments</NavLink>
          <NavLink to="/alerts">Alerts</NavLink>
        </nav>
        {usingMocks && (
          <span className="mock-flag" title="npm run dev:mock: data comes from src/mocks, not Cargo.Api">
            Mock data
          </span>
        )}
      </header>
      <main>
        <Routes>
          <Route path="/" element={<FleetMap />} />
          <Route path="/shipments" element={<Shipments />} />
          <Route path="/shipments/:id" element={<ShipmentDetail />} />
          <Route path="/alerts" element={<Alerts />} />
        </Routes>
      </main>
    </div>
  )
}
