"""The size of each object on the floor. The 3D world and the check of the factory use it."""

import math
from dataclasses import dataclass

from estafet_common.run_file import Arm, Machine, Place, RunFile

from estafet_launcher.machine_models import MACHINE_MODELS

RACK_DEPTH = 0.24
# The rack is a little longer than its row of places.
_RACK_MARGIN = 0.15
ARM_BASE_RADIUS = 0.09


@dataclass(frozen=True, slots=True)
class Row:
    """A row of places on one rack."""

    name: str
    places: tuple[Place, ...]

    @property
    def x(self) -> float:
        """The center of the row."""
        return (self.places[0].x + self.places[-1].x) / 2

    @property
    def y(self) -> float:
        """The center of the row."""
        return (self.places[0].y + self.places[-1].y) / 2

    @property
    def turn(self) -> float:
        """The direction of the row. A part points from the front side to the back side."""
        return self.places[0].turn - math.pi / 2

    @property
    def rack_length(self) -> float:
        """The length of the rack under the row."""
        first, last = self.places[0], self.places[-1]
        return math.dist((first.x, first.y), (last.x, last.y)) + _RACK_MARGIN


def rows(run: RunFile) -> list[Row]:
    """Return all rows of places. The place in a machine is not in a row."""
    places: dict[str, list[Place]] = {}
    for place in run.places:
        if place.type != "machine":
            places.setdefault(place.name.rsplit("-", 1)[0], []).append(place)
    return [Row(name, tuple(row)) for name, row in places.items()]


@dataclass(frozen=True, slots=True)
class Footprint:
    """A rectangle on the floor. The length is along the direction `turn`."""

    name: str
    x: float
    y: float
    length: float
    depth: float
    turn: float

    @property
    def directions(self) -> tuple[tuple[float, float], tuple[float, float]]:
        """The directions of the two sides."""
        cos, sin = math.cos(self.turn), math.sin(self.turn)
        return (cos, sin), (-sin, cos)

    def half_width_along(self, direction: tuple[float, float]) -> float:
        """Return how far the rectangle goes from its center in a direction."""
        return sum(
            size / 2 * abs(side[0] * direction[0] + side[1] * direction[1])
            for size, side in zip((self.length, self.depth), self.directions, strict=True)
        )

    def touches(self, other: Footprint) -> bool:
        """Tell if two rectangles touch. If not, a side of one of them shows a gap."""
        return all(
            abs((other.x - self.x) * direction[0] + (other.y - self.y) * direction[1])
            <= self.half_width_along(direction) + other.half_width_along(direction)
            for direction in (*self.directions, *other.directions)
        )


def _machine(machine: Machine, place: Place) -> Footprint:
    model = MACHINE_MODELS[machine.type]
    return Footprint(
        name=machine.name,
        x=place.x + model.offset * math.cos(place.turn),
        y=place.y + model.offset * math.sin(place.turn),
        length=model.width,
        depth=model.depth,
        turn=place.turn - math.pi / 2,
    )


def _arm(arm: Arm) -> Footprint:
    return Footprint(arm.name, arm.x, arm.y, 2 * ARM_BASE_RADIUS, 2 * ARM_BASE_RADIUS, 0.0)


def footprints(run: RunFile) -> list[Footprint]:
    """Return the area of each object that stands on the floor.

    A machine without a model has no area. The check of the factory finds it.
    """
    places = {place.name: place for place in run.places}
    return [
        *(_arm(arm) for arm in run.arms),
        *(
            _machine(machine, places[machine.name])
            for machine in run.machines
            if machine.type in MACHINE_MODELS
        ),
        *(
            Footprint(row.name, row.x, row.y, row.rack_length, RACK_DEPTH, row.turn)
            for row in rows(run)
        ),
    ]
