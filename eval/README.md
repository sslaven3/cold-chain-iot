# Evaluation harness (Python 3.12)

Owner: **Sean**. Runs seeded scenarios under each mode (A, B, B2) and scores them against
the simulator's ground-truth log. Reads the database read-only.

```
eval/
├── src/coldchain_eval/
│   ├── modes.py            # Mode A/B/B2 + the variable grid
│   ├── metrics.py          # lost %, duplicates, alert delay, recall, false-safe intervals
│   ├── proxy_vs_sensor.py  # SENG564 NOAA rule vs. in-truck sensor verdict
│   └── cli.py              # coldchain-eval plan | run | score
├── results/summary/        # curated result tables (committed)
├── figures/                # charts for slides and the report (committed)
└── tests/
```

Raw run output goes to `eval/runs/` and `eval/results/raw/`, both gitignored.

```bash
cd eval
python -m venv .venv && .venv/Scripts/activate
pip install -e ".[dev]"
pytest
coldchain-eval plan
```
