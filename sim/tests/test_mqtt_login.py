"""Certificate vs. password login (no broker: a stand-in records what paho was told)."""

import ssl
from dataclasses import replace
from pathlib import Path

from truck_sim.config import SimConfig
from truck_sim.uplink import login


class RecordingClient:
    def __init__(self) -> None:
        self.username: tuple | None = None
        self.tls: dict | None = None

    def username_pw_set(self, username, password=None):
        self.username = (username, password)

    def tls_set(self, **kwargs):
        self.tls = kwargs


def test_without_a_cert_dir_the_truck_logs_in_with_its_password() -> None:
    c = RecordingClient()
    login(c, replace(SimConfig(), mqtt_tls_dir=""), "TRK-04", "pw")
    assert c.username == ("TRK-04", "pw")
    assert c.tls is None


def test_with_a_cert_dir_the_truck_uses_its_own_certificate_and_no_password(tmp_path) -> None:
    (tmp_path / "ca.crt").write_text("private CA")
    c = RecordingClient()
    login(c, replace(SimConfig(), mqtt_tls_dir=str(tmp_path)), "TRK-04", "pw")
    # Event Grid needs the username to match the certificate's authentication name.
    assert c.username == ("TRK-04", None)
    assert Path(c.tls["ca_certs"]) == tmp_path / "ca.crt"
    assert Path(c.tls["certfile"]) == tmp_path / "TRK-04.crt"
    assert Path(c.tls["keyfile"]) == tmp_path / "TRK-04.key"
    assert c.tls["cert_reqs"] == ssl.CERT_REQUIRED


def test_without_ca_crt_the_broker_is_checked_against_system_roots(tmp_path) -> None:
    """Azure Event Grid presents a public certificate, so there's no ca.crt to trust."""
    c = RecordingClient()
    login(c, replace(SimConfig(), mqtt_tls_dir=str(tmp_path)), "TRK-04", "pw")
    assert c.tls["ca_certs"] is None
    assert c.tls["cert_reqs"] == ssl.CERT_REQUIRED


def test_lower_case_secret_file_names_are_found(tmp_path) -> None:
    """Azure Container Apps names secret files after lower-case secret names."""
    (tmp_path / "trk-04.crt").write_text("cert")
    (tmp_path / "trk-04.key").write_text("key")
    c = RecordingClient()
    login(c, replace(SimConfig(), mqtt_tls_dir=str(tmp_path)), "TRK-04", "pw")
    assert Path(c.tls["certfile"]) == tmp_path / "trk-04.crt"
    assert Path(c.tls["keyfile"]) == tmp_path / "trk-04.key"


def test_cert_dir_comes_from_the_environment(monkeypatch) -> None:
    monkeypatch.setenv("MQTT_TLS_DIR", "/run/mqtt-certs")
    assert SimConfig().mqtt_tls_dir == "/run/mqtt-certs"
    monkeypatch.delenv("MQTT_TLS_DIR")
    assert SimConfig().mqtt_tls_dir == ""
