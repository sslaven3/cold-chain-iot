# Evaluation harness (Python 3.12)

Owner: **Sean**. Runs seeded outage scenarios under Mode A (no buffer) and Mode B
(store-and-forward) and scores them against the simulator's ground-truth log: readings
lost, duplicates stored, excursions detected and detection delay. Mode B2 (live-first
replay) and the proxy-vs-sensor comparison are stretch goals (architecture doc §11).

Each run gets one shipment (ids start with `EVAL-`), so the processor links that run's
readings to a shipment and checks them. The harness creates it through the API in one call
(`POST /api/shipments` with the run's `departedAt` and `arrivedAt`; `api.py`), so it needs
the API's address and write key. It reads the database directly only to score.
`coldchain-eval cleanup` deletes those shipments with their excursions and alerts, in one
transaction. The readings stay, because `readings` is append-only, and so does any `EVAL-`
shipment someone reviewed (with its excursions and alerts), because `reviews` rows can't be
deleted; `cleanup` lists those.

```
eval/
├── src/coldchain_eval/
│   ├── modes.py            # Mode A/B (B2: stretch) + the variable grid (24 runs)
│   ├── scenarios.py        # one run spec -> a simulator scenario and its shipment window
│   ├── truth.py            # reads ground_truth.jsonl; true excursions from every sample
│   ├── score.py            # lost, duplicates stored, excursions detected, detection delay
│   ├── api.py              # creates each run's EVAL- shipment through the API (write key)
│   ├── db.py               # stored readings and excursions out; cleanup
│   ├── runner.py           # docker compose run truck-sim, once per run
│   ├── summary.py          # scored runs -> one CSV
│   ├── metrics.py          # small shared formulas
│   ├── proxy_vs_sensor.py  # stretch: SENG564 NOAA rule vs. in-truck sensor verdict
│   └── cli.py              # coldchain-eval plan | run | demo | score | summarize | cleanup
├── results/summary/        # curated result tables (committed)
├── figures/                # charts for slides and the report (none committed yet)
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

## Each run

One truck (TRK-07) has a heat soak at minute 10 of the run; its cargo goes over the can
limit (29.4 °C) about 65 simulated minutes later. Its modem goes offline so that the
excursion starts `offset` minutes from the outage start (-5, 0 or +5), for 1, 5, 15 or
60 minutes. The other 11 trucks drive normally. Every run gets its own simulated day in
2025, so runs never share a shipment window. Each A run is followed by its B twin.

| Metric | Meaning |
|---|---|
| `truck_lost_pct` | readings TRK-07 took that never reached the database |
| `duplicates_stored` | rows stored more than once (target 0) |
| `recall` | true excursions that overlap a stored excursion of the same type |
| `start_vs_outage_min` | where the excursion really began relative to the outage |
| `detection` | `live`, or `retroactive` (found only from buffered readings) |
| `delay_sim_min` | first out-of-range sample to `detected_at`, in simulated minutes |
| `start_error_min` | how late the stored excursion starts (Mode A loses the outage) |

The processor checks every 15 s of wall time, so at the default 30x speed the detection
delay has a resolution of about 7.5 simulated minutes.

### The short-freeze case (`--case freeze`)

In the heat matrix above, the cargo stays over the limit to the end of every run, so
every excursion outlasts the outage and Mode A always sees its tail: Mode A's recall is
1 even though it loses readings. The freeze case is an excursion that starts **and ends**
inside an outage, so Mode A should miss it entirely.

TRK-07 parks at minute 10 under a 45 min freeze (-15 °C ambient) on a `mild_day`. Its
cargo drops below 0 °C at about 39 min, bottoms near -2.4 °C, and is back above 0 °C at
about 65 min (measured with the simulator's thermal model). The modem is offline from
30 to 90 min (60 min, the excursion starting 9 min in). It's one A/B pair; run names
end in `_frz`, and the summary's `case` column tells the two cases apart.

## Results

The committed tables are in `results/summary/`:

- **`mode_comparison_20261117t2206.csv`, the heat matrix (24 runs, Nov 17, 30x).**
  Mode B: 0 readings lost, 0 duplicates stored, and a start error of 0 in all 12 runs;
  its excursions were found `retroactive` whenever the cargo crossed the limit during the
  outage. Mode A lost 0.83%, 4.17%, 12.0–12.5%, and 35.3–37.5% of TRK-07's readings for
  the 1, 5, 15, and 60 minute outages, and its excursions started up to 59.7 minutes late.
  Recall was 1.0 in both modes, because every excursion outlasted its outage.
- **`mode_comparison_20261130t1847.csv`, the short-freeze case (one A/B pair, Nov 30,
  30x).** Mode A: recall 0 (0 of 3: the 22-minute freeze plus two single-sample blips at
  0 °C), 50.14% of TRK-07's readings lost, and the verdict Incomplete / Unable to Verify,
  never Not Flagged. Mode B: 3 of 3 found `retroactive`, 0% lost, and the verdict
  Flagged (freeze).
- **`mode_comparison_20261201t2035.csv`, the same freeze pair on Azure (Dec 1, 30x).**
  The simulator ran outside Azure with the trucks' certificates against Event Grid, with
  the Azure truck-sim stopped for the run. Mode A: recall 0 (0 of 3), 50.28% lost, verdict
  Incomplete / Unable to Verify. Mode B: 3 of 3 `retroactive`, 0% lost, Flagged (freeze).

## Running a batch on the VPS

The runs need the whole stack, so they run on the VPS from the repository root. The live
demo fleet is stopped for the batch (it uses the same truck ids) and started again
afterwards, even if a run fails. 24 runs take a little over 2 hours at 30x.

One-time setup. Rocky Linux 9 ships Python 3.9, so install 3.12 first. The checkout is
owned by `coldchain`, so the `eval/` folder must be group-writable, and the harness runs
from source (`PYTHONPATH`): `pip install -e` would need to write into `eval/src`.

```bash
sudo dnf install -y python3.12
cd /opt/cold-chain/app
sudo -u coldchain chmod g+w eval
python3.12 -m venv eval/.venv
eval/.venv/bin/pip install "pandas>=2.2" "psycopg[binary]>=3.2" "matplotlib>=3.9" "httpx>=0.27"
```

Each batch (the `truck-sim` image must include Mode A; `docker compose up -d --build` after
a pull does that):

```bash
cd /opt/cold-chain/app
set -a; . ./.env; set +a
export EVAL_DATABASE_URL="postgresql://$POSTGRES_USER:$POSTGRES_PASSWORD@127.0.0.1:5432/$POSTGRES_DB"
# Each run's shipment is created through the API (POST /api/shipments, /depart, /arrive),
# so the harness needs the API's address and write key (API_WRITE_KEY in .env).
export EVAL_API_URL="https://$DOMAIN/api" EVAL_API_KEY="$API_WRITE_KEY"
alias coldchain-eval='PYTHONPATH=eval/src eval/.venv/bin/python -m coldchain_eval.cli'
coldchain-eval run --dry-run      # writes the scenarios, prints the plan
coldchain-eval run --only 2       # one A/B pair (about 12 minutes)
coldchain-eval run                # the full matrix
coldchain-eval run --case freeze  # the short-freeze A/B pair (about 10 minutes)
coldchain-eval summarize --batch <batch id from the run names>
```

A full batch takes over 2 hours, so start it with `nohup ... &` (or in tmux) to keep it
running after you log out.

Scored runs land in `eval/results/raw/` (gitignored); `summarize` writes
`eval/results/summary/mode_comparison_<batch>.csv`, which is committed with the report.

## The live demo run

`coldchain-eval demo` runs one case of the matrix at 60x for the check-in demo
(`scripts/demo.sh` runs it as its last steps): Mode B, a 60 min outage, and an excursion
that starts 5 min into it. TRK-07's cargo crosses the limit only while it is offline, so
the excursion is found from the replayed readings and stored as `retroactive`. It takes
about 4 minutes, including the settle time, and pauses the live fleet like any run. The
simulator's output goes to `eval/runs/<batch>/<run>.log`, so only the harness lines and
the score are printed. `--mode`, `--outage`, `--offset` and `--speed` change the case.

The shipment is an ordinary `EVAL-` shipment, so `cleanup` removes it with the rest.

