"""How the objects of a factory look from above, and where they are in the factory file."""

from collections.abc import Iterator
from dataclasses import dataclass, replace

from estafet_common.arm_kinematics import longest_reach

from estafet_launcher.equipment import SURFACE_HEIGHT, Equipment, equipment_of
from estafet_launcher.footprints import Footprint, dock_entrances, docked_vehicles
from estafet_launcher.input_files import AreaEntry, Factory

_ORIGIN = (0.0, 0.0)
# A tenth of a millimetre.
_DIGITS = 4


@dataclass(frozen=True, slots=True)
class Point:
    """A point on the floor, relative to the position of an object without its turn."""

    x: float
    y: float


@dataclass(frozen=True, slots=True)
class ObjectPlace:
    """A place for a part, relative to the position of its object."""

    name: str
    x: float
    y: float


@dataclass(frozen=True, slots=True, kw_only=True)
class FloorObject:
    """An object of the factory file. The fleet manager has no place on the floor."""

    path: str
    # All names that the checks use for the object and its parts.
    names: frozenset[str]
    outlines: tuple[tuple[Point, ...], ...] = ()
    entrance: tuple[Point, ...] = ()
    places: tuple[ObjectPlace, ...] = ()
    reach: float | None = None


def _corners(item: Footprint) -> tuple[Point, ...]:
    return tuple(Point(round(x, _DIGITS), round(y, _DIGITS)) for x, y in item.corners)


def _object(path: str, alone: Equipment, name: str | None = None) -> FloorObject:
    """Return an object from the equipment of an area with only this object and the arm."""
    [_, *own] = alone.footprints
    entrances = dock_entrances(alone.places)
    return FloorObject(
        path=path,
        names=frozenset(
            (
                *([name] if name else []),
                *(robot.name for robot in alone.storage_robots),
                *(item.name for item in own),
                *(place.name for place in alone.places),
            )
        ),
        outlines=tuple(_corners(item) for item in (*own, *docked_vehicles(alone.places))),
        entrance=_corners(entrances[0]) if entrances else (),
        places=tuple(
            ObjectPlace(place.name, round(place.x, _DIGITS), round(place.y, _DIGITS))
            for place in alone.places
        ),
    )


def _objects_of_area(factory: Factory, name: str, area: AreaEntry) -> Iterator[FloorObject]:
    """Return the objects of an area. Each one stands alone at the origin, without a turn."""

    def alone(contents: AreaEntry) -> Equipment:
        return equipment_of(replace(factory, areas={name: contents}), {})

    path = f"$.areas.{name}"
    empty = AreaEntry(replace(area.arm, position=_ORIGIN))
    [arm] = alone(empty).footprints
    yield FloorObject(
        path=f"{path}.arm",
        names=frozenset((area.arm.name,)),
        outlines=(_corners(arm),),
        reach=round(longest_reach(SURFACE_HEIGHT), _DIGITS),
    )
    for index, machine in enumerate(area.machines):
        item = replace(machine, position=_ORIGIN, turn=0.0)
        yield _object(f"{path}.machines[{index}]", alone(replace(empty, machines=(item,))))
    for index, row in enumerate(area.places):
        places = replace(row, position=_ORIGIN, turn=0.0)
        yield _object(f"{path}.places[{index}]", alone(replace(empty, places=(places,))))
    for index, entry in enumerate(area.docks):
        dock = replace(entry, position=_ORIGIN, turn=0.0)
        yield _object(f"{path}.docks[{index}]", alone(replace(empty, docks=(dock,))))
    if area.storage is not None:
        rack = replace(area.storage, position=_ORIGIN, turn=0.0)
        # The rack has the name of its robot in the 3D world, and its places have its own name.
        yield _object(f"{path}.storage", alone(replace(empty, storage=rack)), rack.name)


def floor_objects(factory: Factory) -> list[FloorObject]:
    """Return all objects of a factory."""
    objects = [
        item
        for name, area in factory.areas.items()
        for item in _objects_of_area(factory, name, area)
    ]
    if factory.fleet_manager is not None:
        manager = factory.fleet_manager.name
        objects.append(FloorObject(path="$.fleet_manager", names=frozenset((manager,))))
    # A vehicle stands in its dock at the start, and all vehicles have the same size.
    objects += (
        FloorObject(path=f"$.vehicles[{index}]", names=frozenset((vehicle.name,)))
        for index, vehicle in enumerate(factory.vehicles)
    )
    return objects
