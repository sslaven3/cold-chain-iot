"""coldchain-eval CLI. Run it from the repository root on the host with the Compose stack.

    coldchain-eval plan                       # print the run matrix
    coldchain-eval run [--dry-run] [--speed 30] [--only N]
                                              # execute the matrix and score every run
    coldchain-eval score <name>               # re-score one run from its manifest
    coldchain-eval summarize [--batch B]      # scored runs -> eval/results/summary/*.csv
    coldchain-eval cleanup                    # delete EVAL- shipments and their excursions
"""

from __future__ import annotations

import argparse
from pathlib import Path

from .modes import matrix


def main() -> None:
    parser = argparse.ArgumentParser(prog="coldchain-eval")
    sub = parser.add_subparsers(dest="cmd", required=True)
    sub.add_parser("plan")
    run = sub.add_parser("run")
    run.add_argument("--dry-run", action="store_true",
                     help="write the scenarios and print the plan; touch nothing else")
    run.add_argument("--speed", type=float, default=30.0,
                     help="simulated seconds per wall-clock second (default 30)")
    run.add_argument("--only", type=int, metavar="N",
                     help="run only the first N specs of the matrix (a quick check)")
    score = sub.add_parser("score")
    score.add_argument("name")
    summarize = sub.add_parser("summarize")
    summarize.add_argument("--batch", help="only runs whose name contains this batch id")
    sub.add_parser("cleanup")
    args = parser.parse_args()

    if args.cmd == "plan":
        runs = matrix()
        for r in runs:
            print(f"mode={r.mode} outage={r.outage_min}m offset={r.failure_offset_min}m "
                  f"trucks={r.num_trucks} seed={r.seed}")
        print(f"{len(runs)} runs")
    elif args.cmd == "run":
        from .runner import run_batch
        specs = matrix()[: args.only] if args.only else matrix()
        run_batch(specs, args.speed, args.dry_run)
    elif args.cmd == "score":
        from .runner import score_run
        score_run(args.name)
    elif args.cmd == "summarize":
        from . import summary
        from .runner import RAW_DIR
        out = Path("eval/results/summary") / f"mode_comparison_{args.batch or 'all'}.csv"
        print(f"{summary.write(RAW_DIR, out, args.batch or '')} runs -> {out}")
    elif args.cmd == "cleanup":
        from . import db
        with db.connect() as conn:
            exc, shp = db.cleanup(conn)
        print(f"deleted {exc} excursions and {shp} shipments")


if __name__ == "__main__":
    main()
