# WV delivery routes (GeoJSON)

**Stretch goal** (architecture doc §11), not done. Trucks still move in straight lines
between WV cities, and that's what the dashboard's fleet map (added 2026-11-30) shows.

Road geometry fetched once by `sim/scripts/fetch_routes.py` (OSRM) and committed here,
so simulated GPS positions follow real roads.

Planned routes:

| File | Route |
|---|---|
| `morgantown-charleston.geojson` | Morgantown → Charleston |
| `wheeling-huntington.geojson` | Wheeling → Huntington |
| `martinsburg-beckley.geojson` | Martinsburg → Beckley |
