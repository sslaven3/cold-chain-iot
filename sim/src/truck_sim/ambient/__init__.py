"""Ambient temperature providers. Synthetic first; NOAA GHCN-D plugs in later."""

from .base import AmbientProvider, AmbientSample
from .synthetic import SyntheticAmbient


def make_provider(name: str, seed: int) -> AmbientProvider:
    if name == "synthetic":
        return SyntheticAmbient(seed=seed)
    if name == "noaa":
        from .noaa import NoaaAmbient

        return NoaaAmbient()
    raise ValueError(f"unknown AMBIENT_PROVIDER {name!r} (expected synthetic or noaa)")


__all__ = ["AmbientProvider", "AmbientSample", "SyntheticAmbient", "make_provider"]
