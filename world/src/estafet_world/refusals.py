"""Why the world program refuses a request. Both versions of the world use these."""

from dataclasses import dataclass
from typing import Literal


@dataclass(frozen=True, slots=True)
class UnknownName:
    """The run has no arm, machine, part or place with this name."""

    kind: Literal["arm", "machine", "part", "place"]
    name: str


@dataclass(frozen=True, slots=True)
class ArmIsMoving:
    """The arm does one movement at a time."""

    arm: str


@dataclass(frozen=True, slots=True)
class PlaceIsFull:
    """A place can have only one part."""

    place: str
    part: str


@dataclass(frozen=True, slots=True)
class MachineIsEmpty:
    """A machine cannot process a part that it does not have."""

    machine: str


type Refusal = UnknownName | ArmIsMoving | PlaceIsFull | MachineIsEmpty
