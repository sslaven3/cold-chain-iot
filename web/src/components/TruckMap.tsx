import { useEffect, useMemo, useRef } from 'react'
import { Link } from 'react-router-dom'
import { CircleMarker, MapContainer, Popup, TileLayer, Tooltip, useMap } from 'react-leaflet'
import { latLngBounds, type LatLngTuple } from 'leaflet'
import 'leaflet/dist/leaflet.css'
import { fmtDateTime, fmtTemp } from '../format'
import { status, warmest, type Row } from '../truckStatus'

// West Virginia, for before any truck has a position.
const WV_CENTER: LatLngTuple = [38.6, -80.6]
const WV_ZOOM = 7

// Marker colors follow the status badges: green only for a truck reporting now.
const statusColor: Record<string, string> = {
  'badge ok': '--safe',
  'badge warn': '--warn',
  'badge neutral': '--nodata',
}

const cssVar = (name: string) =>
  getComputedStyle(document.documentElement).getPropertyValue(name).trim() || '#888'

const mph = (kph: number) => Math.round(kph * 0.621371)

/**
 * Each truck at its latest GPS position, colored by the same status rules as the table
 * (Reporting, Catching up, Silent). Trucks that never sent a position aren't drawn.
 */
export default function TruckMap({ rows, now }: { rows: Row[]; now: number }) {
  const placed = useMemo(
    () => rows.filter((r) => r.latest?.lat != null && r.latest?.lon != null),
    [rows],
  )
  // Resolved once per render so markers follow light and dark mode.
  const colors = Object.fromEntries(
    Object.entries(statusColor).map(([cls, v]) => [cls, cssVar(v)]),
  )

  return (
    <div className="card fleet-map">
      <MapContainer center={WV_CENTER} zoom={WV_ZOOM} scrollWheelZoom={false} className="map-frame">
        <TileLayer
          url="https://tile.openstreetmap.org/{z}/{x}/{y}.png"
          attribution='&copy; <a href="https://www.openstreetmap.org/copyright">OpenStreetMap</a> contributors'
          maxZoom={18}
        />
        <FitOnce points={placed.map((r) => [r.latest!.lat!, r.latest!.lon!] as LatLngTuple)} />
        {placed.map(({ truck, latest, shipment }) => {
          const st = status(latest, now)
          const color = colors[st.className] ?? colors['badge neutral']
          const temp = warmest(latest!)
          return (
            <CircleMarker key={truck.truckId} center={[latest!.lat!, latest!.lon!]} radius={9}
              pathOptions={{ color: '#fff', weight: 2, fillColor: color, fillOpacity: 0.95 }}>
              <Tooltip permanent direction="right" offset={[10, 0]} className="truck-label">
                {truck.truckId}
              </Tooltip>
              <Popup>
                <div className="truck-popup">
                  <div><strong>{truck.truckId}</strong> <span className={st.className}>{st.label}</span></div>
                  <div className="sub">{st.detail}</div>
                  <div>Last reading {fmtDateTime(latest!.eventTime)}</div>
                  <div>
                    Cargo {fmtTemp(temp)}
                    {latest!.speedKph != null && ` · ${mph(latest!.speedKph)} mph`}
                  </div>
                  {shipment
                    ? <div>Carrying <Link to={`/shipments/${shipment.shipmentId}`}>{shipment.shipmentId}</Link></div>
                    : <div className="sub">No shipment in transit</div>}
                </div>
              </Popup>
            </CircleMarker>
          )
        })}
      </MapContainer>
      <ul className="legend">
        <li><span className="swatch" style={{ background: colors['badge ok'] }} /> Reporting</li>
        <li><span className="swatch" style={{ background: colors['badge warn'] }} /> Silent or catching up</li>
        <li className="sub">
          {placed.length} of {rows.length} trucks have a position · each dot is the truck's last reading
        </li>
      </ul>
    </div>
  )
}

/** Fits the map to the trucks the first time positions arrive, then leaves panning to the user. */
function FitOnce({ points }: { points: LatLngTuple[] }) {
  const map = useMap()
  const done = useRef(false)
  useEffect(() => {
    if (done.current || points.length === 0) return
    done.current = true
    map.fitBounds(latLngBounds(points), { padding: [40, 40], maxZoom: 10 })
  }, [map, points])
  return null
}
