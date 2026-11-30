"""Runtime settings, read from environment variables (see .env.example)."""

from __future__ import annotations

import os
from dataclasses import dataclass, field
from pathlib import Path


def _env(name: str, default: str) -> str:
    return os.environ.get(name, default)


@dataclass(frozen=True)
class SimConfig:
    mqtt_host: str = field(default_factory=lambda: _env("MQTT_HOST", "localhost"))
    mqtt_port: int = field(default_factory=lambda: int(_env("MQTT_PORT", "1883")))
    # Set: TLS on mqtt_port with a client certificate per truck, read from
    # <dir>/ca.crt and <dir>/<truck id>.crt/.key (scripts/make-mqtt-certs.sh). The broker
    # takes the username from the certificate, so no password is sent.
    # Empty: the old username/password login with mqtt_truck_password (fallback).
    mqtt_tls_dir: str = field(default_factory=lambda: _env("MQTT_TLS_DIR", ""))
    mqtt_truck_password: str = field(default_factory=lambda: _env("MQTT_TRUCK_PASSWORD", ""))
    # The broker fires the Last Will ~1.5x keepalive after a truck goes silent
    mqtt_keepalive_s: int = field(default_factory=lambda: int(_env("MQTT_KEEPALIVE_S", "30")))
    max_inflight: int = 100
    num_trucks: int = field(default_factory=lambda: int(_env("NUM_TRUCKS", "12")))
    # simulated seconds per wall-clock second
    sim_speed: float = field(default_factory=lambda: float(_env("SIM_SPEED", "1")))
    seed: int = field(default_factory=lambda: int(_env("SIM_SEED", "560")))
    ambient_provider: str = field(default_factory=lambda: _env("AMBIENT_PROVIDER", "synthetic"))
    ambient_profile: str = field(default_factory=lambda: _env("AMBIENT_PROFILE", "mild_day"))
    # Name of a file in scenario_dir. Set, it runs that scenario once and exits.
    scenario: str = field(default_factory=lambda: _env("SIM_SCENARIO", ""))
    scenario_dir: str = field(default_factory=lambda: _env("SCENARIO_DIR", "scenarios"))
    sample_interval_s: float = 10.0
    # B: store-and-forward (every reading is kept until the broker acknowledges it).
    # A: upload only while connected; a reading that can't go out at once is dropped.
    # Mode A exists for the evaluation (architecture doc section 6).
    uplink_mode: str = field(default_factory=lambda: _env("UPLINK_MODE", "B"))
    buffer_dir: str = field(default_factory=lambda: _env("BUFFER_DIR", "./out/buffers"))
    log_dir: str = field(default_factory=lambda: _env("LOG_DIR", "./logs"))
    control_port: int = field(default_factory=lambda: int(_env("CONTROL_PORT", "8090")))

    @staticmethod
    def truck_id(n: int) -> str:
        return f"TRK-{n:02d}"

    def tls_files(self, identity: str) -> tuple[str | None, str, str]:
        """(ca, cert, key) paths for one MQTT identity in mqtt_tls_dir.

        ca is <dir>/ca.crt when it exists: a private CA, as on the VPS, where Mosquitto's
        certificate comes from scripts/make-mqtt-certs.sh. Without it, ca is None and the
        broker is checked against the system's trusted roots, which is what Azure Event
        Grid's public certificate needs. The certificate and key are <identity>.crt/.key,
        or their lower-case names: Azure Container Apps mounts secrets as files named
        after the secret, and secret names must be lower case.
        """
        d = Path(self.mqtt_tls_dir)

        def find(name: str) -> str:
            exact, lower = d / name, d / name.lower()
            return str(lower if not exact.exists() and lower.exists() else exact)

        ca = d / "ca.crt"
        return (str(ca) if ca.exists() else None,
                find(f"{identity}.crt"), find(f"{identity}.key"))

    @staticmethod
    def topic(truck_id: str, kind: str) -> str:
        """kind: telemetry | events | status | cmd (contracts/README.md)."""
        return f"wvicba/v1/trucks/{truck_id}/{kind}"
