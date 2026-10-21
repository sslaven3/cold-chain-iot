"""coldchain-eval CLI.

    coldchain-eval plan              # print the run matrix
    coldchain-eval run  [--dry-run]  # execute it via the sim-control API (TODO)
    coldchain-eval score <run_id>    # score one run against ground truth (TODO)
"""

from __future__ import annotations

import argparse

from .modes import matrix


def main() -> None:
    parser = argparse.ArgumentParser(prog="coldchain-eval")
    sub = parser.add_subparsers(dest="cmd", required=True)
    sub.add_parser("plan")
    run = sub.add_parser("run")
    run.add_argument("--dry-run", action="store_true")
    score = sub.add_parser("score")
    score.add_argument("run_id")
    args = parser.parse_args()

    if args.cmd == "plan":
        runs = matrix()
        for r in runs:
            print(f"mode={r.mode} outage={r.outage_min}m offset={r.failure_offset_min}m "
                  f"trucks={r.num_trucks} seed={r.seed}")
        print(f"{len(runs)} runs")
    else:
        raise SystemExit(f"'{args.cmd}' not implemented yet")


if __name__ == "__main__":
    main()
