"""Why the world program refuses a request. Both versions of the world use these."""

from dataclasses import dataclass
from typing import Literal


@dataclass(frozen=True, slots=True)
class UnknownName:
    """The run has no object with this name."""

    kind: Literal["arm", "device", "machine", "part", "place", "storage robot", "vehicle"]
    name: str


@dataclass(frozen=True, slots=True)
class RobotIsMoving:
    """An arm or a storage robot does one movement at a time."""

    kind: Literal["arm", "storage robot"]
    name: str


@dataclass(frozen=True, slots=True)
class PlaceIsFull:
    """A place can have only one part."""

    place: str
    part: str


@dataclass(frozen=True, slots=True)
class MachineIsEmpty:
    """A machine cannot process a part that it does not have."""

    machine: str


type Refusal = UnknownName | RobotIsMoving | PlaceIsFull | MachineIsEmpty
