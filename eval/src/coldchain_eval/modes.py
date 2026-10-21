"""Experiment modes and the variable grid."""

from __future__ import annotations

from dataclasses import dataclass
from enum import StrEnum
from itertools import product


class Mode(StrEnum):
    A = "A"    # upload only while connected (QoS 0, no buffer)
    B = "B"    # buffered store-and-forward (QoS 1, FIFO replay)
    B2 = "B2"  # buffered with live-first replay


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


def matrix(seeds: tuple[int, ...] = (560,)) -> list[RunSpec]:
    return [RunSpec(m, o, f, n, s)
            for m, o, f, n, s in product(Mode, OUTAGE_MIN, FAILURE_OFFSET_MIN, NUM_TRUCKS, seeds)]
