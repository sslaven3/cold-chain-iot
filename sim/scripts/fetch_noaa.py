"""Fetch GHCN-D daily TMAX/TMIN for stations near the WV routes into sim/data/noaa/.

Usage (needs the `noaa` extra: pip install -e ".[noaa]"):
    python scripts/fetch_noaa.py --date 2024-07-15 --date 2025-01-21 --date 2024-10-02

TODO (Weeks 3-4): read station list (ghcnd-stations.txt), pick stations nearest each
route segment, pull the by-year CSVs from s3://noaa-ghcn-pds (anonymous), convert tenths
of a degree C to C, write the prepared CSVs described in data/noaa/README.md.
"""

from __future__ import annotations

import argparse


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--date", action="append", required=True, help="YYYY-MM-DD, repeatable")
    parser.add_argument("--out", default="data/noaa")
    args = parser.parse_args()
    raise SystemExit(f"not implemented yet (requested {args.date} -> {args.out})")


if __name__ == "__main__":
    main()
