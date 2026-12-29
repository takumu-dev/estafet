"""The size of each object on the floor. The 3D world and the check of the factory use it."""

import math
from collections.abc import Iterable, Iterator, Sequence
from dataclasses import dataclass

from estafet_common import vehicle_shape
from estafet_common.part_locks import row_name, storage_rack_name
from estafet_common.run_file import Arm, Machine, Place, PlaceType, StorageRobot

from estafet_launcher.machine_models import MACHINE_MODELS
from estafet_launcher.storage_rack import (
    CELL_DEPTH,
    LANE_DEPTH,
    REACH,
    TABLE_DEPTH,
    TABLE_LENGTH,
    lane_length,
    size_of,
)

RACK_DEPTH = 0.24
# The rack is a little longer than its row of places.
_RACK_MARGIN = 0.15
ARM_BASE_RADIUS = 0.09
# The places of these types stand in rows, and each row is one rack.
RACK_TYPES: frozenset[PlaceType] = frozenset({"waiting", "bay", "reject"})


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


def rows(places: Iterable[Place]) -> list[Row]:
    """Return all rows of places. The other places are parts of a different object."""
    found: dict[str, list[Place]] = {}
    for place in places:
        if place.type in RACK_TYPES:
            found.setdefault(row_name(place.name), []).append(place)
    return [Row(name, tuple(row)) for name, row in found.items()]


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

    @property
    def corners(self) -> tuple[tuple[float, float], ...]:
        """The four corners, counterclockwise."""
        (ax, ay), (bx, by) = self.directions
        length, depth = self.length / 2, self.depth / 2
        return tuple(
            (
                self.x + ax * length * along + bx * depth * across,
                self.y + ay * length * along + by * depth * across,
            )
            for along, across in ((-1, -1), (1, -1), (1, 1), (-1, 1))
        )

    def distance_to(self, x: float, y: float) -> float:
        """Return how far a point is from the rectangle. It is 0 for a point inside."""
        gaps = (
            max(0.0, abs((x - self.x) * side[0] + (y - self.y) * side[1]) - size / 2)
            for size, side in zip((self.length, self.depth), self.directions, strict=True)
        )
        return math.hypot(*gaps)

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


def _storage(robot: StorageRobot) -> Iterator[Footprint]:
    """Return the area of the cells with the lane, and the area of the transfer places."""
    cos, sin = math.cos(robot.turn), math.sin(robot.turn)
    _, columns = size_of(robot)
    front, back = -LANE_DEPTH / 2, REACH + CELL_DEPTH / 2
    for name, middle, depth, length in (
        (storage_rack_name(robot.name), (front + back) / 2, back - front, lane_length(columns)),
        (f"{robot.name}-table", -REACH, TABLE_DEPTH, TABLE_LENGTH),
    ):
        # The depth is along the direction of the robot.
        yield Footprint(
            name, robot.x + middle * cos, robot.y + middle * sin, depth, length, robot.turn
        )


def footprints(
    arms: Iterable[Arm],
    machines: Iterable[Machine],
    storage_robots: Iterable[StorageRobot],
    places: Sequence[Place],
) -> list[Footprint]:
    """Return the area of each object that stands on the floor.

    A machine without a model has no area. The check of the factory finds it.
    """
    place_of = {place.name: place for place in places}
    return [
        *(_arm(arm) for arm in arms),
        *(
            _machine(machine, place_of[machine.name])
            for machine in machines
            if machine.type in MACHINE_MODELS
        ),
        *(area for robot in storage_robots for area in _storage(robot)),
        *(
            Footprint(row.name, row.x, row.y, row.rack_length, RACK_DEPTH, row.turn)
            for row in rows(places)
        ),
    ]


def docked_vehicles(places: Iterable[Place]) -> list[Footprint]:
    """Return the area of a vehicle in each dock."""
    return [
        Footprint(dock.name, dock.x, dock.y, vehicle_shape.LENGTH, vehicle_shape.WIDTH, dock.turn)
        for dock in places
        if dock.type == "dock"
    ]


def dock_entrances(places: Iterable[Place]) -> list[Footprint]:
    """Return the area that a vehicle needs between each dock and its approach point."""
    way = vehicle_shape.APPROACH_DISTANCE
    return [
        Footprint(
            dock.name,
            dock.x - way / 2 * math.cos(dock.turn),
            dock.y - way / 2 * math.sin(dock.turn),
            way + vehicle_shape.LENGTH,
            vehicle_shape.WIDTH,
            dock.turn,
        )
        for dock in places
        if dock.type == "dock"
    ]
