# Web dashboard (React + Vite + TypeScript)

Owner: **Sean**. Responsive, so it also demos on a phone.

Committed scope (architecture doc §7): truck online/offline status (no map), a shipment
list, and a shipment detail page with the cargo temperature chart, the heat and freeze
thresholds, excursions, and gaps shown as No Data. The dashboard polls `Cargo.Api`.

Stretch features added Nov 29 – 30, 2026: a fleet map, a New shipment page
and Depart/Arrive buttons, an Alerts page, a Review card and a Needs review filter, a
Sequence gaps card, the timeline from the server (`/api/shipments/{id}/timeline`), and
live updates over SignalR (pages re-fetch on events and keep polling as a fallback; the
top bar shows Live or Reconnecting).

**Writes need the API write key.** The first time you create a shipment, depart, arrive,
review, or acknowledge an alert, the dashboard asks for `API_WRITE_KEY` and keeps it in
that browser's local storage.

**Temperatures are °C in the API; the dashboard shows °F.** Convert every temperature
(readings, thresholds, excursion peaks) with one shared helper (°F = °C × 9/5 + 32) just
before display, and label values °F. Don't convert in the API or the mocks.

Stack: React, React Router, Recharts, Leaflet (react-leaflet, OpenStreetMap tiles) for the
fleet map, and `@microsoft/signalr` for live updates.

```
src/
├── api/client.ts      # fetch wrapper for /api; POSTs send X-Api-Key
├── api/types.ts       # response shapes (see ../contracts/api-draft.md)
├── api/mock.ts        # mock Cargo.Api for `npm run dev:mock`
├── api/live.ts        # SignalR connection to /hubs/live: useLive, useLiveStatus
├── mocks/*.json       # mock responses, generated from the dev seed
├── components/        # badges, timeline chart, fleet map, alert list, review card
├── truckStatus.ts     # truck status rules shared by the table and the map
├── timeline.ts        # helpers for the server-built timeline
└── pages/             # Trucks (table and map), Shipments, New shipment, Shipment detail, Alerts
mocks/                 # export.sql + make-mocks.sh: regenerate src/mocks from the seed
```

```bash
npm install
npm run dev        # http://localhost:5173, proxies /api and /hubs to Cargo.Api on :8080
npm run dev:mock   # same, but /api is answered from src/mocks (no backend needed)
npm run lint
npm run build
```

### Mock mode

`npm run dev:mock` serves the API's `GET` endpoints
([`../contracts/api-draft.md`](../contracts/api-draft.md)) from `src/mocks/*.json`, so the
pages work without a backend. The top bar shows **Mock data** while it's on. It's
read-only (writes show an error) and has no live updates. Mock code is loaded only in
that mode and isn't in the production build.

The mocks are the dev seed's ten shipments (details, timelines, and alerts), built by
[`mocks/export.sql`](mocks/export.sql). Regenerate them (Docker only, about a minute)
after changing the seed, the migrations or the export queries:

```bash
sh web/mocks/make-mocks.sh
```

Good pages to start from: `/shipments/SHIP-0005` (outage, backfill, retroactive heat
excursion), `/shipments/SHIP-0004` (lost data, Incomplete), `/shipments/SHIP-0009`
(not departed).

Decided 2026-10-28: a custom React dashboard with the reduced scope above, not Grafana.

On Azure the same image is served with `scripts/azure/nginx.conf`, which forwards `/api`,
`/swagger`, and `/hubs` to the internal `cargo-api` app; `nginx.conf` here is for the VPS,
where Caddy does that routing.
