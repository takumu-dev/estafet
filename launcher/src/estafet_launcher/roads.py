"""Checks that the vehicles can drive between all docks, and measures how far this is.

The fleet manager calculates the real paths. This check has a simple grid, and it must only find out
before the start if there is a path.
"""

import heapq
import itertools
import math
from collections.abc import Iterator, Mapping, Sequence

from estafet_common.vehicle_shape import CLEARANCE, TURN_RADIUS

from estafet_launcher.footprints import Footprint

type Point = tuple[float, float]
type _Cell = tuple[int, int]

# The distance between two points of the grid, in metres.
_GRID = 0.1
# The vehicles can also drive around the outside of the factory.
_BORDER = 2.0
# The center of a vehicle that turns stays away from each object by this distance, in metres.
_SPACE = TURN_RADIUS + CLEARANCE
_NEIGHBORS = tuple(
    (dx, dy, math.hypot(dx, dy) * _GRID)
    for dx, dy in itertools.product((-1, 0, 1), repeat=2)
    if (dx, dy) != (0, 0)
)


def _cells_near(item: Footprint) -> Iterator[_Cell]:
    """Return the points of the grid where a vehicle is too near to an object."""
    # No point that is farther away than this can be too near, so the check does not look at it.
    reach = math.hypot(item.length, item.depth) / 2 + _SPACE
    columns, lines = (
        range(math.floor((center - reach) / _GRID), math.ceil((center + reach) / _GRID) + 1)
        for center in (item.x, item.y)
    )
    for cell in itertools.product(columns, lines):
        if item.distance_to(cell[0] * _GRID, cell[1] * _GRID) < _SPACE:
            yield cell


class Roads:
    """The floor where a vehicle can drive and turn."""

    def __init__(self, objects: Sequence[Footprint]) -> None:
        """Keep the vehicles away from these objects."""
        self._taken = {cell for item in objects for cell in _cells_near(item)}
        size = max((math.hypot(item.length, item.depth) for item in objects), default=0.0)
        self._x_range, self._y_range = (
            (
                min((getattr(item, axis) for item in objects), default=0.0) - size - _BORDER,
                max((getattr(item, axis) for item in objects), default=0.0) + size + _BORDER,
            )
            for axis in ("x", "y")
        )

    def distances(self, start: Point, ends: Mapping[str, Point]) -> dict[str, float]:
        """Return how far it is from a point to other points, for each one with a path."""
        found: dict[str, float] = {}
        cells = {name: self._cell(end) for name, end in ends.items()}
        first = self._cell(start)
        if first is None:
            return found
        distances = {first: 0.0}
        waiting = [(0.0, first)]
        while waiting and len(found) < len(ends):
            distance, cell = heapq.heappop(waiting)
            if distance > distances[cell]:
                continue
            found |= {name: distance for name, end in cells.items() if end == cell}
            for neighbor, step in self._neighbors(cell):
                if distance + step < distances.get(neighbor, math.inf):
                    distances[neighbor] = distance + step
                    heapq.heappush(waiting, (distance + step, neighbor))
        return found

    def _neighbors(self, cell: _Cell) -> Iterator[tuple[_Cell, float]]:
        for dx, dy, step in _NEIGHBORS:
            neighbor = cell[0] + dx, cell[1] + dy
            if self._is_free(neighbor):
                yield neighbor, step

    def _is_free(self, cell: _Cell) -> bool:
        return (
            cell not in self._taken
            and self._x_range[0] <= cell[0] * _GRID <= self._x_range[1]
            and self._y_range[0] <= cell[1] * _GRID <= self._y_range[1]
        )

    def _cell(self, point: Point) -> _Cell | None:
        """Return the nearest free point of the grid, or None if all near ones are not free.

        A vehicle in front of a dock is as near to the dock as possible, so the nearest point of the
        grid can be too near.
        """
        x, y = point[0] / _GRID, point[1] / _GRID
        near = itertools.product(
            range(math.floor(x) - 1, math.ceil(x) + 2), range(math.floor(y) - 1, math.ceil(y) + 2)
        )
        return min(
            filter(self._is_free, near), key=lambda cell: math.dist(cell, (x, y)), default=None
        )
