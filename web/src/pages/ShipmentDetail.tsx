import { useParams } from 'react-router-dom'

export default function ShipmentDetail() {
  const { id } = useParams()
  return (
    <section>
      <h1>Shipment {id}</h1>
      {/* TODO (Nov 18):
          - timeline bands: Safe · Excursion · No Data · Backfilled (Recharts)
          - incident replay
          - review flow: Concern Found / No Concern Found / Not Enough Information
          - CSV/PDF export */}
      <p className="muted">Timeline, review and export go here.</p>
    </section>
  )
}
