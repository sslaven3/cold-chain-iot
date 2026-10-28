# NOAA GHCN-D data (committed, offline-first)

**Stretch goal** (architecture doc §11). The committed plan uses simulated weather
profiles (summer heat, winter freeze, mild day) instead of real NOAA data.

Prepared CSVs written by `sim/scripts/fetch_noaa.py` so demos and evaluation runs never
depend on a live NOAA call. Raw downloads go in `raw/` and `cache/` (gitignored).

Planned files:

- `stations.csv`: `station_id, name, lat, lon, elevation_m`
- `daily_<YYYY-MM-DD>.csv`: `station_id, date, tmax_c, tmin_c`, for the chosen summer heat
  day, winter freeze day and mild control day (all within the last 5 years, per SENG564)

Source: `s3://noaa-ghcn-pds` (public, no credentials needed).
