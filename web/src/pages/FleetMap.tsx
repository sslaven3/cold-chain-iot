import { useEffect, useState } from 'react'
import { MapContainer, TileLayer } from 'react-leaflet'
import { api, type Truck } from '../api/client'

// West Virginia
const WV_CENTER: [number, number] = [38.6, -80.6]

export default function FleetMap() {
  const [trucks, setTrucks] = useState<Truck[]>([])
  const [error, setError] = useState<string | null>(null)

  useEffect(() => {
    api.trucks().then(setTrucks).catch((e: Error) => setError(e.message))
  }, [])

  return (
    <section>
      <h1>Fleet</h1>
      <p className="muted">
        {error ? `API unavailable: ${error}` : `${trucks.length} trucks registered`}
      </p>
      {/* TODO (Nov 11): live truck markers from /hubs/live, route lines, status colors */}
      <MapContainer center={WV_CENTER} zoom={7} className="map">
        <TileLayer
          attribution='&copy; <a href="https://www.openstreetmap.org/copyright">OpenStreetMap</a> contributors'
          url="https://{s}.tile.openstreetmap.org/{z}/{x}/{y}.png"
        />
      </MapContainer>
    </section>
  )
}
