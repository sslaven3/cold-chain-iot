# Web dashboard (React + Vite + TypeScript)

Owner: **Sean** (or the third team member, if one joins). Responsive, so it also demos on
a phone.

Stack: React, React Router, Leaflet (OSM tiles) via react-leaflet, Recharts,
`@microsoft/signalr`.

```
src/
├── api/client.ts      # fetch wrapper for /api (types mirror the OpenAPI spec)
├── api/live.ts        # SignalR connection to /hubs/live
└── pages/             # Fleet map, Shipments, Shipment detail (timeline/review/export), Alerts
```

```bash
npm install
npm run dev     # http://localhost:5173, proxies /api and /hubs to Cargo.Api on :8080
npm run lint
npm run build
```

Open decision (lock by Nov 11): custom dashboard vs. Grafana-only. The SENG564 Figma Make
prototype (`docs/reference/seng564-prototype-brief.md`) can seed the shipment list and
review screens.
