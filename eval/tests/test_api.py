"""The harness's API client, against a small fake Cargo.Api on localhost."""

import json
import threading
from datetime import UTC, datetime
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

import pytest

from coldchain_eval.api import Api, ApiError

START = datetime(2025, 1, 2, 18, 0, tzinfo=UTC)
END = datetime(2025, 1, 2, 20, 40, tzinfo=UTC)


class FakeApi(BaseHTTPRequestHandler):
    calls: list[tuple[str, str, str, dict | None]] = []
    fail_create = False

    def _reply(self, status: int, body: object) -> None:
        data = json.dumps(body).encode()
        self.send_response(status)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def do_GET(self) -> None:  # noqa: N802 (http.server's naming)
        self.calls.append(("GET", self.path, self.headers["X-Api-Key"], None))
        self._reply(200, [{"truckId": "TRK-07", "carrierId": "blackwater-own"}])

    def do_POST(self) -> None:  # noqa: N802
        length = int(self.headers.get("Content-Length", 0))
        body = json.loads(self.rfile.read(length) or b"null")
        self.calls.append(("POST", self.path, self.headers["X-Api-Key"], body))
        if self.path == "/api/shipments" and self.fail_create:
            self._reply(409, {"title": "Conflict",
                              "detail": "the truck is carrying another shipment"})
        else:
            status = 201 if self.path == "/api/shipments" else 200
            self._reply(status, {"shipmentId": "x"})

    def log_message(self, *args: object) -> None:
        pass


@pytest.fixture
def server():
    FakeApi.calls = []
    FakeApi.fail_create = False
    httpd = ThreadingHTTPServer(("127.0.0.1", 0), FakeApi)
    threading.Thread(target=httpd.serve_forever, daemon=True).start()
    yield f"http://127.0.0.1:{httpd.server_address[1]}/api"
    httpd.shutdown()


def test_create_eval_shipment_records_the_whole_trip_in_one_call(server) -> None:
    Api(server, "k3y").create_eval_shipment("EVAL-X_01", "TRK-07", START, END, "heat soak")

    # One call: departing in the past and arriving later would leave the trip open-ended
    # in between, which overlaps the truck's later shipments.
    assert [(m, p) for m, p, _, _ in FakeApi.calls] == [
        ("GET", "/api/trucks"),
        ("POST", "/api/shipments"),
    ]
    assert {key for _, _, key, _ in FakeApi.calls} == {"k3y"}
    created = FakeApi.calls[1][3]
    assert created["shipmentId"] == "EVAL-X_01"
    assert created["carrierId"] == "blackwater-own"
    assert created["profileId"] == "can-std"
    assert created["departedAt"] == "2025-01-02T18:00:00Z"
    assert created["arrivedAt"] == "2025-01-02T20:40:00Z"


def test_api_error_carries_the_problem_detail(server) -> None:
    FakeApi.fail_create = True
    with pytest.raises(ApiError, match="409 the truck is carrying another shipment"):
        Api(server, "k3y").create_eval_shipment("EVAL-X_02", "TRK-07", START, END, "d")


def test_unknown_truck_is_an_error(server) -> None:
    with pytest.raises(ApiError, match="No truck TRK-99"):
        Api(server, "k3y").create_eval_shipment("EVAL-X_03", "TRK-99", START, END, "d")


def test_from_env_needs_url_and_key(monkeypatch) -> None:
    monkeypatch.delenv("EVAL_API_URL", raising=False)
    monkeypatch.setenv("EVAL_API_KEY", "k")
    with pytest.raises(ApiError, match="EVAL_API_URL"):
        Api.from_env()
    monkeypatch.setenv("EVAL_API_URL", "https://example.test/api/")
    monkeypatch.delenv("EVAL_API_KEY")
    with pytest.raises(ApiError, match="EVAL_API_KEY"):
        Api.from_env()
    monkeypatch.setenv("EVAL_API_KEY", "k")
    assert Api.from_env().base_url == "https://example.test/api"
