# Evaluation harness (Python 3.12)

Owner: **Sean**. Runs seeded outage scenarios under Mode A (no buffer) and Mode B
(store-and-forward) and scores them against the simulator's ground-truth log: readings
lost, duplicates stored, excursions detected and detection delay. Reads the database
read-only. Mode B2 (live-first replay) and the proxy-vs-sensor comparison are stretch
goals (architecture doc §11).

```
eval/
├── src/coldchain_eval/
│   ├── modes.py            # Mode A/B (B2: stretch) + the variable grid
│   ├── metrics.py          # lost, duplicates stored, excursions detected, detection delay
│   ├── proxy_vs_sensor.py  # stretch: SENG564 NOAA rule vs. in-truck sensor verdict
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
