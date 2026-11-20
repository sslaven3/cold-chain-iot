"""Experiment modes and the variable grid."""

from __future__ import annotations

from dataclasses import dataclass
from enum import StrEnum
from itertools import product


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


OUTAGE_MIN = (1, 5, 15, 60)
FAILURE_OFFSET_MIN = (-5, 0, 5)
NUM_TRUCKS = (12,)
SEEDS = (560,)


# Modes in the committed comparison. B2 is stretch (architecture doc section 11).
MODES = (Mode.A, Mode.B)


def matrix(seeds: tuple[int, ...] = SEEDS, modes: tuple[Mode, ...] = MODES) -> list[RunSpec]:
    """Each A run is followed by its B twin, so a partial batch still compares like with like."""
    return [RunSpec(m, o, f, n, s)
            for o, f, n, s, m in product(OUTAGE_MIN, FAILURE_OFFSET_MIN, NUM_TRUCKS, seeds, modes)]
