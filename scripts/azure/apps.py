"""Writes one Container Apps definition per app (out/apps/<name>.json) for up.sh.

Each file is the app's ARM resource body, which up.sh PUTs with `az rest` (create or
update). `az containerapp create --yaml` with the same content fails in Azure CLI 2.92
("could not be converted to System.Boolean"), while the API accepts it directly.
The files hold secrets (the database password, the API write key, MQTT private keys), so
they go in scripts/azure/out/ (gitignored) and up.sh deletes them afterwards.

Usage: python apps.py   (up.sh exports the settings below as environment variables)
"""

from __future__ import annotations

import json
import os
from pathlib import Path

E = os.environ
OUT = Path(E["OUT"]) / "apps"
CERTS = Path(E["CERTS"])
ACR_SERVER = f"{E['ACR']}.azurecr.io"
TAG = E["TAG"]
NUM_TRUCKS = int(E.get("NUM_TRUCKS", "12"))
CERT_DIR = "/mnt/mqtt-certs"

PG_CONN = (f"Host={E['PG_HOST']};Database={E['PG_DB']};Username={E['PG_ADMIN']};"
           f"Password={E['PG_PASSWORD']};SSL Mode=Require")

# Same settings as the Compose stack's x-dotnet-env.
DOTNET_ENV = [
    {"name": "ConnectionStrings__Postgres", "secretRef": "pg-conn"},
    {"name": "DOTNET_ENVIRONMENT", "value": "Production"},
    {"name": "ASPNETCORE_ENVIRONMENT", "value": "Production"},
    {"name": "TZ", "value": "UTC"},
]


def cert_secrets(identities: list[str]) -> tuple[list[dict], list[dict]]:
    """Secrets holding each identity's certificate and key, and the volume entries that
    mount them as <identity>.crt/.key (lower case: secret files must be)."""
    secrets, files = [], []
    for ident in identities:
        for ext in ("crt", "key"):
            name = f"{ident.lower()}-{ext}"
            secrets.append({"name": name, "value": (CERTS / f"{ident}.{ext}").read_text()})
            files.append({"secretRef": name, "path": f"{ident.lower()}.{ext}"})
    return secrets, files


def app(name: str, *, env: list[dict], secrets: list[dict], replicas: int,
        ingress: dict | None = None, cert_files: list[dict] | None = None,
        cpu: float = 0.25, memory: str = "0.5Gi") -> dict:
    container = {
        "name": name,
        "image": f"{ACR_SERVER}/{name}:{TAG}",
        "env": env,
        "resources": {"cpu": cpu, "memory": memory},
    }
    template: dict = {
        "containers": [container],
        "scale": {"minReplicas": replicas, "maxReplicas": replicas},
    }
    if cert_files:
        container["volumeMounts"] = [{"volumeName": "mqtt-certs", "mountPath": CERT_DIR}]
        template["volumes"] = [{"name": "mqtt-certs", "storageType": "Secret",
                                "secrets": cert_files}]
    config: dict = {
        "activeRevisionsMode": "Single",
        "registries": [{"server": ACR_SERVER, "identity": E["IDENTITY_ID"]}],
        "secrets": secrets,
    }
    if ingress:
        config["ingress"] = ingress
    return {
        "location": E["REGION"],
        "identity": {"type": "UserAssigned", "userAssignedIdentities": {E["IDENTITY_ID"]: {}}},
        "properties": {
            "managedEnvironmentId": E["CAE_ID"],
            "configuration": config,
            "template": template,
        },
    }


def main() -> None:
    OUT.mkdir(parents=True, exist_ok=True)
    pg = [{"name": "pg-conn", "value": PG_CONN}]
    trucks = [f"TRK-{i:02d}" for i in range(1, NUM_TRUCKS + 1)]

    ingest_secrets, ingest_files = cert_secrets(["cargo-ingest"])
    truck_secrets, truck_files = cert_secrets(trucks)

    apps = {
        # Internal ingress only: the dashboard's nginx forwards /api and /hubs to it.
        "cargo-api": app(
            "cargo-api", replicas=1,
            env=DOTNET_ENV + [
                {"name": "ASPNETCORE_URLS", "value": "http://+:8080"},
                {"name": "Api__WriteKey", "secretRef": "api-write-key"},
            ],
            secrets=pg + [{"name": "api-write-key", "value": E["API_WRITE_KEY"]}],
            ingress={"external": False, "targetPort": 8080, "transport": "auto"}),
        "cargo-processor": app("cargo-processor", replicas=1, env=DOTNET_ENV, secrets=pg),
        # Event Grid's server certificate is public: CaFile empty trusts the system store.
        # Sessions last at most 8 hours there, and $share keeps working (unlike Mosquitto 2.0).
        "cargo-ingest": app(
            "cargo-ingest", replicas=1,
            env=DOTNET_ENV + [
                {"name": "Mqtt__Host", "value": E["EG_HOST"]},
                {"name": "Mqtt__Port", "value": "8883"},
                {"name": "Mqtt__Username", "value": "cargo-ingest"},
                {"name": "Mqtt__CaFile", "value": ""},
                {"name": "Mqtt__CertFile", "value": f"{CERT_DIR}/cargo-ingest.crt"},
                {"name": "Mqtt__KeyFile", "value": f"{CERT_DIR}/cargo-ingest.key"},
                {"name": "Mqtt__SessionExpirySeconds", "value": "28800"},
            ],
            secrets=pg + ingest_secrets, cert_files=ingest_files),
        "web": app(
            "web", replicas=1, env=[], secrets=[],
            ingress={"external": True, "targetPort": 80, "transport": "auto"}),
        # No ca.crt in its folder, so it checks Event Grid against the system's roots.
        "truck-sim": app(
            "truck-sim", replicas=1,
            env=[
                {"name": "MQTT_HOST", "value": E["EG_HOST"]},
                {"name": "MQTT_PORT", "value": "8883"},
                {"name": "MQTT_TLS_DIR", "value": CERT_DIR},
                {"name": "NUM_TRUCKS", "value": str(NUM_TRUCKS)},
                {"name": "SIM_SPEED", "value": "1"},
                {"name": "SIM_SEED", "value": "560"},
                {"name": "AMBIENT_PROVIDER", "value": "synthetic"},
                {"name": "AMBIENT_PROFILE", "value": "mild_day"},
                {"name": "UPLINK_MODE", "value": "B"},
            ],
            secrets=truck_secrets, cert_files=truck_files),
    }
    for name, spec in apps.items():
        path = OUT / f"{name}.json"
        path.write_text(json.dumps(spec, indent=2), encoding="utf-8")
        print(path)


if __name__ == "__main__":
    main()
