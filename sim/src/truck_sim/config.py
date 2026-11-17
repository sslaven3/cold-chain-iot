"""Runtime settings, read from environment variables (see .env.example)."""

from __future__ import annotations

import os
from dataclasses import dataclass, field


def _env(name: str, default: str) -> str:
    return os.environ.get(name, default)


@dataclass(frozen=True)
class SimConfig:
    mqtt_host: str = field(default_factory=lambda: _env("MQTT_HOST", "localhost"))
    mqtt_port: int = field(default_factory=lambda: int(_env("MQTT_PORT", "1883")))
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

    @staticmethod
    def topic(truck_id: str, kind: str) -> str:
        """kind: telemetry | events | status | cmd (contracts/README.md)."""
        return f"wvicba/v1/trucks/{truck_id}/{kind}"
