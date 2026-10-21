export default function Shipments() {
  return (
    <section>
      <h1>Shipments</h1>
      {/* TODO (Nov 18): filterable table (carrier, route, date range, verdict), as in the
          SENG564 audit dashboard. Verdicts: Not Flagged · Flagged · Incomplete / Unable to
          Verify · Flagged + Incomplete. */}
      <p className="muted">Shipment list goes here.</p>
    </section>
  )
}
