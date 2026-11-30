"""Cargo.Api calls for evaluation runs (standard library only).

Each run's EVAL- shipment is created through the shipment endpoints: POST /shipments,
then /depart and /arrive with the run's simulated start and end (past dates, in 2025).
The rest of the harness (picking free days, scoring, cleanup) still reads and writes the
database directly, since the API has no endpoints for those.

Environment:
  EVAL_API_URL       the API base, e.g. https://<DOMAIN>/api (scripts/demo.sh sets it)
  EVAL_API_KEY       the API write key (API_WRITE_KEY in .env), sent as X-Api-Key

TLS is always verified, since requests carry the write key.
"""

from __future__ import annotations

import json
import os
import urllib.error
import urllib.request
from dataclasses import dataclass
from datetime import UTC, datetime
from typing import Any


class ApiError(SystemExit):
    """A failed API call. A SystemExit, so the CLI stops with the message, as db.connect does."""


@dataclass(frozen=True)
class Api:
    base_url: str
    write_key: str

    @classmethod
    def from_env(cls) -> Api:
        url = os.environ.get("EVAL_API_URL", "").rstrip("/")
        key = os.environ.get("EVAL_API_KEY", "")
        if not url:
            raise ApiError("Set EVAL_API_URL to the API base, e.g. https://<DOMAIN>/api.")
        if not key:
            raise ApiError("Set EVAL_API_KEY to the API write key (API_WRITE_KEY in .env).")
        return cls(url, key)

    def request(self, method: str, path: str, body: Any = None) -> Any:
        data = None if body is None else json.dumps(body).encode()
        req = urllib.request.Request(
            self.base_url + path, data=data, method=method,
            headers={"Content-Type": "application/json", "X-Api-Key": self.write_key})
        try:
            with urllib.request.urlopen(req, timeout=15) as res:
                return json.loads(res.read() or b"null")
        except urllib.error.HTTPError as e:
            raise ApiError(f"{method} {path} failed: {e.code} {_problem(e)}") from e
        except urllib.error.URLError as e:
            raise ApiError(f"{method} {path} failed: {e.reason} ({self.base_url})") from e

    def truck_carrier(self, truck_id: str) -> str:
        for truck in self.request("GET", "/trucks"):
            if truck["truckId"] == truck_id:
                return truck["carrierId"]
        raise ApiError(f"No truck {truck_id} in GET /trucks.")

    def create_eval_shipment(self, shipment_id: str, truck_id: str,
                             start: datetime, end: datetime, description: str) -> None:
        """A can shipment on the eval truck that departs at start and arrives at end."""
        self.request("POST", "/shipments", {
            "shipmentId": shipment_id,
            "batchId": shipment_id,
            "beerName": "Evaluation run",
            "brewer": description,
            "containerType": "can",
            "profileId": "can-std",
            "carrierId": self.truck_carrier(truck_id),
            "truckId": truck_id,
            "origin": {"name": "Evaluation"},
            "destination": {"name": "Evaluation"},
        })
        self.request("POST", f"/shipments/{shipment_id}/depart", {"at": _iso(start)})
        self.request("POST", f"/shipments/{shipment_id}/arrive", {"at": _iso(end)})


def _iso(t: datetime) -> str:
    return t.astimezone(UTC).isoformat().replace("+00:00", "Z")


def _problem(e: urllib.error.HTTPError) -> str:
    """The ProblemDetails message (detail, or the field errors), or the raw body."""
    try:
        body = json.loads(e.read())
    except (ValueError, OSError):
        return e.reason or ""
    if body.get("errors"):
        return "; ".join(f"{k}: {' '.join(v)}" for k, v in body["errors"].items())
    return body.get("detail") or body.get("title") or ""
