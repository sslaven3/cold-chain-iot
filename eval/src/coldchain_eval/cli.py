"""coldchain-eval CLI. Run it from the repository root on the host with the Compose stack.

    coldchain-eval plan [--case heat|freeze]  # print the run matrix
    coldchain-eval run [--case heat|freeze] [--dry-run] [--speed 30] [--only N]
                                              # execute the matrix and score every run
    coldchain-eval demo [--speed 60] [--mode B] [--outage 60] [--offset 5]
                                              # one run for the live demo (scripts/demo.sh)
    coldchain-eval score <name>               # re-score one run from its manifest
    coldchain-eval summarize [--batch B]      # scored runs -> eval/results/summary/*.csv
    coldchain-eval cleanup                    # delete EVAL- shipments, their excursions and alerts
"""

from __future__ import annotations

import argparse
from pathlib import Path

from .modes import NUM_TRUCKS, SEEDS, Case, Mode, RunSpec, matrix


def main() -> None:
    parser = argparse.ArgumentParser(prog="coldchain-eval")
    sub = parser.add_subparsers(dest="cmd", required=True)
    case_help = ("heat: the 24-run matrix (long heat soaks). freeze: the A/B pair with a "
                 "short freeze that starts and ends inside a 60 min outage")
    plan = sub.add_parser("plan")
    plan.add_argument("--case", choices=[c.value for c in Case], default=Case.HEAT.value,
                      help=case_help)
    run = sub.add_parser("run")
    run.add_argument("--case", choices=[c.value for c in Case], default=Case.HEAT.value,
                     help=case_help)
    run.add_argument("--dry-run", action="store_true",
                     help="write the scenarios and print the plan; touch nothing else")
    run.add_argument("--speed", type=float, default=30.0,
                     help="simulated seconds per wall-clock second (default 30)")
    run.add_argument("--only", type=int, metavar="N",
                     help="run only the first N specs of the matrix (a quick check)")
    # The default is the matrix's B/60/+5 case: the heat soak crosses the limit 5 min into
    # a 60 min outage, so only the replayed readings show it (detection: retroactive).
    # At 60x the run takes under 3 minutes, plus the processor's settle time.
    demo = sub.add_parser("demo", help="one heat-soak run for the live demo")
    demo.add_argument("--speed", type=float, default=60.0)
    demo.add_argument("--mode", choices=[Mode.A.value, Mode.B.value], default=Mode.B.value)
    demo.add_argument("--outage", type=int, default=60, metavar="MIN")
    demo.add_argument("--offset", type=int, default=5, metavar="MIN",
                      help="excursion start relative to the outage start")
    score = sub.add_parser("score")
    score.add_argument("name")
    summarize = sub.add_parser("summarize")
    summarize.add_argument("--batch", help="only runs whose name contains this batch id")
    sub.add_parser("cleanup")
    args = parser.parse_args()

    if args.cmd == "plan":
        runs = matrix(case=Case(args.case))
        for r in runs:
            print(f"case={r.case} mode={r.mode} outage={r.outage_min}m "
                  f"offset={r.failure_offset_min}m trucks={r.num_trucks} seed={r.seed}")
        print(f"{len(runs)} runs")
    elif args.cmd == "run":
        from .runner import run_batch
        specs = matrix(case=Case(args.case))
        specs = specs[: args.only] if args.only else specs
        run_batch(specs, args.speed, args.dry_run)
    elif args.cmd == "demo":
        from .runner import run_batch
        spec = RunSpec(Mode(args.mode), args.outage, args.offset, NUM_TRUCKS[0], SEEDS[0])
        run_batch([spec], args.speed, quiet=True)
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
            done = db.cleanup(conn)
        print(f"deleted {done.shipments} shipments, {done.excursions} excursions, "
              f"and {done.alerts} alerts")
        if done.reviewed:
            print("kept reviewed shipments (reviews are append-only): "
                  + ", ".join(done.reviewed))


if __name__ == "__main__":
    main()
