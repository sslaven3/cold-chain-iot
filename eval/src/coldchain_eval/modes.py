"""Experiment modes and the variable grid."""

from __future__ import annotations

from dataclasses import dataclass
from enum import StrEnum
from itertools import product


class Case(StrEnum):
    HEAT = "heat"      # long heat soak: the cargo stays over the limit to the end of the run
    FREEZE = "freeze"  # short freeze that starts and ends inside the outage (see scenarios.py)


class Mode(StrEnum):
    A = "A"    # upload only while connected (no buffer; QoS 1, so only the buffer differs)
    B = "B"    # buffered store-and-forward (QoS 1, FIFO replay)
    B2 = "B2"  # buffered with live-first replay (stretch: not in the simulator yet)


@dataclass(frozen=True)
class RunSpec:
    mode: Mode
    outage_min: int
    failure_offset_min: int  # failure start relative to outage start (negative = before)
    num_trucks: int
    seed: int
    case: Case = Case.HEAT


OUTAGE_MIN = (1, 5, 15, 60)
FAILURE_OFFSET_MIN = (-5, 0, 5)
NUM_TRUCKS = (12,)
SEEDS = (560,)


# The short-freeze case: one 60 min outage, with the ~25 min excursion starting 9 min in,
# so it begins and ends while the truck is offline. Mode A should miss it entirely
# (recall below 1); Mode B should find it in the replay.
FREEZE_OUTAGE_MIN = (60,)
FREEZE_OFFSET_MIN = (9,)

# Modes in the committed comparison. B2 is stretch (architecture doc section 11).
MODES = (Mode.A, Mode.B)


def matrix(seeds: tuple[int, ...] = SEEDS, modes: tuple[Mode, ...] = MODES,
           case: Case = Case.HEAT) -> list[RunSpec]:
    """Each A run is followed by its B twin, so a partial batch still compares like with like."""
    outages, offsets = ((OUTAGE_MIN, FAILURE_OFFSET_MIN) if case is Case.HEAT
                        else (FREEZE_OUTAGE_MIN, FREEZE_OFFSET_MIN))
    return [RunSpec(m, o, f, n, s, case)
            for o, f, n, s, m in product(outages, offsets, NUM_TRUCKS, seeds, modes)]
