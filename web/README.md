# Web dashboard (React + Vite + TypeScript)

Owner: **Sean** (or the third team member, if one joins). Responsive, so it also demos on
a phone.

Stack: React, React Router, Leaflet (OSM tiles) via react-leaflet, Recharts,
`@microsoft/signalr`.

```
src/
├── api/client.ts      # fetch wrapper for /api
├── api/types.ts       # response shapes (draft: ../contracts/api-draft.md)
├── api/mock.ts        # mock Cargo.Api for `npm run dev:mock`
├── api/live.ts        # SignalR connection to /hubs/live
├── mocks/*.json       # mock responses, generated from the dev seed
├── components/        # verdict badges, timeline chart
└── pages/             # Fleet map, Shipments, Shipment detail (timeline/review/export), Alerts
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

Until `Cargo.Api` has the endpoints, `npm run dev:mock` serves the draft API
([`../contracts/api-draft.md`](../contracts/api-draft.md)) from `src/mocks/*.json`. The
top bar shows **Mock data** while it's on. Mock code is loaded only in that mode and
isn't in the production build.

The mocks are the dev seed's ten shipments, built by
[`mocks/export.sql`](mocks/export.sql). Regenerate them (Docker only, about a minute)
after changing the seed, the migrations or the export queries:

```bash
sh web/mocks/make-mocks.sh
```

Good pages to start from: `/shipments/SHIP-0005` (outage, backfill, retroactive heat
excursion), `/shipments/SHIP-0004` (lost data, Incomplete), `/shipments/SHIP-0009`
(not departed).

Open decision (lock by Nov 11): custom dashboard vs. Grafana-only. The SENG564 Figma Make
prototype (`docs/reference/seng564-prototype-brief.md`) can seed the shipment list and
review screens.
