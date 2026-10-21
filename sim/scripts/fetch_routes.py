"""Fetch road geometry for the WV delivery routes once and save it as GeoJSON.

Usage:
    python scripts/fetch_routes.py

TODO (Weeks 3-4): call the public OSRM route service
(/route/v1/driving/{lon,lat};{lon,lat}?overview=full&geometries=geojson) for each route
in data/routes/README.md and write data/routes/<name>.geojson. Respect OSRM's
usage policy: run once, commit the output.
"""

from __future__ import annotations

ROUTES = {
    "morgantown-charleston": ((39.6295, -79.9559), (38.3498, -81.6326)),
    "wheeling-huntington": ((40.0640, -80.7209), (38.4192, -82.4452)),
    "martinsburg-beckley": ((39.4562, -77.9639), (37.7782, -81.1882)),
}


def main() -> None:
    raise SystemExit(f"not implemented yet ({len(ROUTES)} routes defined)")


if __name__ == "__main__":
    main()
