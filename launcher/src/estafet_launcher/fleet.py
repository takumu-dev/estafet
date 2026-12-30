"""Makes the data of the vehicles, and checks that they can drive between all areas."""

import math
from collections import Counter
from collections.abc import Iterator, Sequence
from dataclasses import dataclass

from estafet_common.run_file import (
    Dock,
    Fleet,
    FleetManager,
    Place,
    PlannedTransport,
    Vehicle,
    VehicleSize,
    VehicleTrip,
)
from estafet_common.vehicle_shape import (
    APPROACH_DISTANCE,
    CLEARANCE,
    LENGTH,
    TURN_RADIUS,
    WIDTH,
)

from estafet_launcher.device_programs import VEHICLE
from estafet_launcher.equipment import Equipment, dock_name
from estafet_launcher.footprints import Footprint, dock_entrances, docked_vehicles
from estafet_launcher.input_files import Factory
from estafet_launcher.problems import FactoryProblem
from estafet_launcher.roads import Roads

# Rounded numbers must not change if a point is exactly at the smallest distance.
_ROUNDING = 1e-6


@dataclass(frozen=True, slots=True)
class NoFleet:
    """Why the vehicles of a factory cannot do their work."""

    problems: tuple[FactoryProblem, ...]


def _dock(place: Place) -> Dock:
    return Dock(
        name=place.name,
        approach_x=place.x - APPROACH_DISTANCE * math.cos(place.turn),
        approach_y=place.y - APPROACH_DISTANCE * math.sin(place.turn),
    )


def _wrong_entries(factory: Factory) -> Iterator[FactoryProblem]:
    """Check the product and the start of each vehicle, and the number of docks."""
    starts = Counter(vehicle.start for vehicle in factory.vehicles)
    docks = {f"{name}/{dock.name}" for name, area in factory.areas.items() for dock in area.docks}
    for vehicle in factory.vehicles:
        if vehicle.start not in docks:
            yield FactoryProblem(
                f"{vehicle.name}: The factory has no dock {vehicle.start}.", (vehicle.name,)
            )
        if (vehicle.vendor, vehicle.model) != (VEHICLE.vendor, VEHICLE.model):
            product = f"{vehicle.vendor} {vehicle.model}"
            yield FactoryProblem(
                f"{vehicle.name}: The start command has no simulated vehicle {product}.",
                (vehicle.name,),
            )
    for start in sorted(start for start, count in starts.items() if count > 1):
        yield FactoryProblem(
            f"More than one vehicle starts at the dock {start}.",
            tuple(vehicle.name for vehicle in factory.vehicles if vehicle.start == start),
        )
    for name, area in factory.areas.items():
        if len(area.docks) < len(factory.vehicles):
            yield FactoryProblem(
                f"The area {name} has {len(area.docks)} docks, but it needs one for each of the "
                f"{len(factory.vehicles)} vehicles.",
                area=name,
            )


def _wrong_positions(
    docks: Sequence[Place], objects: Sequence[Footprint]
) -> Iterator[FactoryProblem]:
    """Check that a vehicle can go into each dock, and that it can turn in front of it."""
    vehicles = docked_vehicles(docks)
    for place in docks:
        dock = _dock(place)
        for item in (*objects, *(vehicle for vehicle in vehicles if vehicle.name != dock.name)):
            space = item.distance_to(dock.approach_x, dock.approach_y)
            if space < TURN_RADIUS + CLEARANCE - _ROUNDING:
                yield FactoryProblem(
                    f"In front of the dock {dock.name}, {item.name} is too near for a turn.",
                    (dock.name, item.name),
                )
    for entrance in dock_entrances(docks):
        for item in objects:
            if entrance.touches(item):
                yield FactoryProblem(
                    f"The object {item.name} is in the way of the dock {entrance.name}.",
                    (item.name, entrance.name),
                )
        for vehicle in vehicles:
            if vehicle.name != entrance.name and entrance.touches(vehicle):
                yield FactoryProblem(
                    f"A vehicle in the dock {vehicle.name} is in the way of {entrance.name}.",
                    (vehicle.name, entrance.name),
                )


def _transports(
    docks: Sequence[Place], objects: Sequence[Footprint], trip: VehicleTrip
) -> Iterator[PlannedTransport | FactoryProblem]:
    """Return the planned time between each two areas, or a problem if there is no path.

    A path must also exist when other vehicles stand in all docks. It then never happens that two
    vehicles wait for each other.
    """
    roads = Roads([*objects, *docked_vehicles(docks)])
    points = {place.name: (_dock(place).approach_x, _dock(place).approach_y) for place in docks}
    lengths: dict[tuple[str, str], float] = {}
    for start in docks:
        ends = {place.name: points[place.name] for place in docks if place.area != start.area}
        distances = roads.distances(points[start.name], ends)
        for end in docks:
            if end.area == start.area:
                continue
            if end.name not in distances:
                yield FactoryProblem(
                    f"No vehicle can drive from the dock {start.name} to {end.name}.",
                    (start.name, end.name),
                )
                continue
            areas = start.area, end.area
            length = distances[end.name] + 2 * APPROACH_DISTANCE
            # The fleet manager selects the docks, so the plan uses the longest way.
            lengths[areas] = max(lengths.get(areas, 0.0), length)
    for (start_area, end_area), length in lengths.items():
        yield PlannedTransport(start_area, end_area, round(trip.duration(length), 1))


def fleet_of(factory: Factory, equipment: Equipment) -> Fleet | NoFleet | None:
    """Return the vehicles of a factory, or the reasons why they cannot do their work.

    A factory without vehicles has none.
    """
    manager, trip = factory.fleet_manager, factory.planned_times.vehicle_trip
    if manager is None:
        return None
    docks = [place for place in equipment.places if place.type == "dock"]
    problems = [*_wrong_entries(factory), *_wrong_positions(docks, equipment.footprints)]
    if trip is None:
        text = "The factory has vehicles, but no planned time for vehicle_trip."
        problems.append(FactoryProblem(text, (manager.name,)))
    # A dock in a wrong position has no way to it, and this is not a different problem.
    if trip is None or problems:
        return NoFleet(tuple(problems))
    transports = list(_transports(docks, equipment.footprints, trip))
    if problems := [item for item in transports if isinstance(item, FactoryProblem)]:
        return NoFleet(tuple(problems))
    return Fleet(
        manager=FleetManager(
            name=manager.name,
            plugin=manager.plugin,
            vendor=manager.vendor,
            model=manager.model,
            address=manager.address,
            settings=manager.settings,
        ),
        vehicles=tuple(
            Vehicle(
                name=vehicle.name,
                vendor=vehicle.vendor,
                model=vehicle.model,
                start=dock_name(*vehicle.start.split("/")),
            )
            for vehicle in factory.vehicles
        ),
        vehicle_size=VehicleSize(length=LENGTH, width=WIDTH, clearance=CLEARANCE),
        docks=tuple(_dock(place) for place in docks),
        planned_trip=trip,
        planned_transports=tuple(item for item in transports if isinstance(item, PlannedTransport)),
    )
