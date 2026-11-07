"""Ambient temperature providers. Synthetic first; NOAA GHCN-D plugs in later."""

from .base import AmbientProvider, AmbientSample
from .synthetic import PROFILES, SyntheticAmbient


def make_provider(name: str, seed: int, profile: str = "mild_day") -> AmbientProvider:
    if name == "synthetic":
        if profile not in PROFILES:
            raise ValueError(f"unknown AMBIENT_PROFILE {profile!r} (expected one of "
                             f"{', '.join(sorted(PROFILES))})")
        tmin_c, tmax_c = PROFILES[profile]
        return SyntheticAmbient(tmin_c=tmin_c, tmax_c=tmax_c, seed=seed)
    if name == "noaa":
        from .noaa import NoaaAmbient

        return NoaaAmbient()
    raise ValueError(f"unknown AMBIENT_PROVIDER {name!r} (expected synthetic or noaa)")


__all__ = ["PROFILES", "AmbientProvider", "AmbientSample", "SyntheticAmbient", "make_provider"]
