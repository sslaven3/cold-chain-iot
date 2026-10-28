# Web dashboard (React + Vite + TypeScript)

Owner: **Sean**. Responsive, so it also demos on a phone.

Committed scope (architecture doc §7): truck online/offline status (no map), a shipment
list, and a shipment detail page with the cargo temperature chart, the heat and freeze
thresholds, excursions, and gaps shown as No Data. The dashboard polls `Cargo.Api`.

**Temperatures are °C in the API; the dashboard shows °F.** Convert every temperature
(readings, thresholds, excursion peaks) with one shared helper (°F = °C × 9/5 + 32) just
before display, and label values °F. Don't convert in the API or the mocks.

Stack: React, React Router, Recharts. Leaflet (react-leaflet) and `@microsoft/signalr` are
installed for the stretch fleet map and live feed.

```
src/
├── api/client.ts      # fetch wrapper for /api
├── api/types.ts       # response shapes (draft: ../contracts/api-draft.md)
├── api/mock.ts        # mock Cargo.Api for `npm run dev:mock`
├── api/live.ts        # SignalR connection to /hubs/live (stretch)
├── mocks/*.json       # mock responses, generated from the dev seed
├── components/        # verdict badges, timeline chart
└── pages/             # Fleet (status; map is stretch), Shipments, Shipment detail; Alerts and review/export are stretch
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

Decided 2026-10-28: a custom React dashboard with the reduced scope above, not Grafana.
