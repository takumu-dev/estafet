"""What a vehicle must do, without the form of the messages."""

import math
from dataclasses import dataclass


@dataclass(frozen=True, slots=True)
class Pose:
    """The center of the vehicle on the floor, and its direction in radians."""

    x: float
    y: float
    turn: float

    def distance_to(self, x: float, y: float) -> float:
        """Return how far a point is from the center."""
        return math.dist((self.x, self.y), (x, y))


@dataclass(frozen=True, slots=True)
class Point:
    """A point where the vehicle can turn."""

    name: str
    x: float
    y: float


@dataclass(frozen=True, slots=True)
class Leg:
    """A straight line to a point. The vehicle can also drive it back."""

    name: str
    end: Point
    is_backward: bool


@dataclass(frozen=True, slots=True)
class Trip:
    """The way to a dock. At its end, the vehicle waits for a trigger."""

    order: str
    start: Point
    legs: tuple[Leg, ...]
    # The direction of the vehicle in the dock.
    turn: float
    # The name of the action that is the wait at the end.
    wait: str

    @property
    def points(self) -> tuple[Point, ...]:
        """All points, with the start."""
        return self.start, *(leg.end for leg in self.legs)

    @property
    def dock(self) -> str:
        """The name of the dock at the end."""
        return self.points[-1].name


@dataclass(frozen=True, slots=True)
class DriveFailure:
    """Why the vehicle cannot go on. People must then look at it."""

    reason: str
