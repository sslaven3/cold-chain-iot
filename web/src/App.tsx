import { NavLink, Route, Routes } from 'react-router-dom'
import Trucks from './pages/Trucks'
import Shipments from './pages/Shipments'
import ShipmentDetail from './pages/ShipmentDetail'
import NewShipment from './pages/NewShipment'
import { usingMocks } from './api/client'

export default function App() {
  return (
    <div className="app">
      <header className="topbar">
        <span className="brand">WVICBA Cold-Chain Monitor</span>
        <nav>
          <NavLink to="/" end>Trucks</NavLink>
          <NavLink to="/shipments">Shipments</NavLink>
        </nav>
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
          <Route path="/shipments/:id" element={<ShipmentDetail />} />
        </Routes>
      </main>
    </div>
  )
}
