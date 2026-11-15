# Event Grid MQTT spike

A throwaway test that answers the open questions in `docs/azure-deployment-plan.md` before we commit to Azure Event Grid's MQTT broker with certificate logins. It creates a small Event Grid namespace set up the way our stack would use it, runs the checks, and deletes it.

| Test | Question | Why it matters |
| --- | --- | --- |
| T1 | Does a retained message reach a new wildcard subscriber (`wvicba/v1/trucks/+/status`)? | The watcher and dashboard learn truck status this way. |
| T2 | Is a Last Will sent with `retain=True` delivered and kept as retained? | A crashed truck must show `offline`, not a stale `online`. |
| T3 | How many messages queue for an offline persistent session, and does the session survive? | The docs say 100 messages or 1 MB. Overflow loses readings while ingest restarts. |
| T4 | What session expiry is granted when ingest asks for 24 hours? | The docs say 8 hours at most. |
| T5 | Can two ingest sessions share one identity and a `$share` subscription? | That's the fix for T3: a second replica keeps receiving during a restart. |
| T6 | Is a truck stopped from publishing to another truck's topics? | Same rule as `infra/mosquitto/acl`, for the security write-up. |

## Results (2026-11-15, East US)

Event Grid passed everything we rely on, so the plan switched to it. See `docs/azure-deployment-plan.md`.

```
T1  PASS  new wildcard subscriber got the retained status (retain flag set)
T2  PASS  Last Will delivered live and kept as the retained status
T4  INFO  asked for 86400 s; broker granted 28800
T3  INFO  published 150 (150 acked) while ingest was offline; session present on reconnect: True; delivered 150 (seq 0-149)
T5  PASS  20 published; session A got 11, session B got 9
T6  PASS  denied (PUBACK reason 135, disconnected=False)
```

The run used the default `SubjectMatchesAuthenticationName` validation with the uploaded CA, and the session limits set by `provision.sh` worked without changes in the portal.

## Run it

Needs the Azure CLI 2.53.1 or newer (`winget install Microsoft.AzureCLI`), then `az login`. Run the commands from the repo root in Git Bash.

```bash
sh scripts/eventgrid-spike/make-certs.sh
```

```bash
sh scripts/eventgrid-spike/provision.sh
```

Wait about two minutes for the permissions to apply, then run the test:

```bash
sim/.venv/Scripts/python scripts/eventgrid-spike/spike_test.py
```

```bash
sh scripts/eventgrid-spike/teardown.sh
```

The whole run takes about 5 minutes. T2 can wait up to 90 seconds for the broker to notice the dropped connection.

## Cost

The namespace is billed for every hour it exists, so run `teardown.sh` right after the test. A same-day run should cost well under $1. Check that it's gone with `az group exists -n coldchain-egspike`.

## If provisioning fails

`provision.sh` saves the namespace name in `out/spike.env` before creating anything, so rerunning it after a failure reuses the same namespace.

- **Session limits** (`maximumClientSessionsPerAuthenticationName`, `maximumSessionExpiryInHours`): a failure there is only a warning. Set them in the portal under the namespace's Configuration page, then run the test.
- **CA upload**: `az eventgrid namespace ca-certificate create --certificate <file>` returned 400 ("must be in valid PEM format") for a valid PEM file, so the script uploads the CA with `az rest` against the ARM API instead. If that fails, upload `out/certs/ca.crt` in the portal under "CA certificates", named `spike-ca`, and rerun `provision.sh`.
- **Certificate matching**: if clients can't connect with `SubjectMatchesAuthenticationName`, tear down and rerun with per-certificate thumbprints, which skip the CA:

```bash
VALIDATION=ThumbprintMatch sh scripts/eventgrid-spike/provision.sh
```

If the MQTT host name isn't printed at the end, copy it from the namespace's Overview page into `out/spike.env` as `HOST=...`.

## Checking the script without Azure

`--local HOST:PORT` runs the same tests over plain MQTT with no certificates, against a broker that allows anonymous logins. Against Mosquitto 2.0.20, T1, T2, and T5 pass, and T3 delivers all 150 queued messages. T6 fails there because that broker has no access rules.
