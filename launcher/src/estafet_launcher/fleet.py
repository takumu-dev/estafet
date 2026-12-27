"""Makes the data of the vehicles, and checks that they can drive between all areas."""

import math
from collections.abc import Iterable, Iterator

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

from estafet_launcher.footprints import Footprint, dock_entrances, docked_vehicles
from estafet_launcher.input_files import Factory, FileProblems, FleetManagerEntry
from estafet_launcher.roads import Roads

# The vendor and the model of the only vehicle with a 3D model and a program.
_PRODUCT = ("Trolvanti", "V1")
# Rounded numbers must not change if a point is exactly at the smallest distance.
_ROUNDING = 1e-6


def dock_name(area: str, dock: str) -> str:
    """Return the name of a dock in the run file. Two areas can use the same name for a dock."""
    return f"{area}-{dock}"


def _dock(place: Place) -> Dock:
    return Dock(
        name=place.name,
        approach_x=place.x - APPROACH_DISTANCE * math.cos(place.turn),
        approach_y=place.y - APPROACH_DISTANCE * math.sin(place.turn),
    )


def _wrong_entries(factory: Factory) -> Iterator[str]:
    """Check the product and the start of each vehicle, and the number of docks."""
    starts = [vehicle.start for vehicle in factory.vehicles]
    docks = {f"{name}/{dock.name}" for name, area in factory.areas.items() for dock in area.docks}
    for vehicle in factory.vehicles:
        if vehicle.start not in docks:
            yield f"{vehicle.name}: The factory has no dock {vehicle.start}."
        if (vehicle.vendor, vehicle.model) != _PRODUCT:
            product = f"{vehicle.vendor} {vehicle.model}"
            yield f"{vehicle.name}: The start command has no simulated vehicle {product}."
    for start in sorted({start for start in starts if starts.count(start) > 1}):
        yield f"More than one vehicle starts at the dock {start}."
    for name, area in factory.areas.items():
        if len(area.docks) < len(factory.vehicles):
            yield (
                f"The area {name} has {len(area.docks)} docks, but it needs one for each of the "
                f"{len(factory.vehicles)} vehicles."
            )


def _wrong_positions(docks: list[Place], objects: list[Footprint]) -> Iterator[str]:
    """Check that a vehicle can go into each dock, and that it can turn in front of it."""
    vehicles = docked_vehicles(docks)
    for place in docks:
        dock = _dock(place)
        for item in (*objects, *(vehicle for vehicle in vehicles if vehicle.name != dock.name)):
            space = item.distance_to(dock.approach_x, dock.approach_y)
            if space < TURN_RADIUS + CLEARANCE - _ROUNDING:
                yield f"In front of the dock {dock.name}, {item.name} is too near for a turn."
    for entrance in dock_entrances(docks):
        for item in objects:
            if entrance.touches(item):
                yield f"The object {item.name} is in the way of the dock {entrance.name}."
        for vehicle in vehicles:
            if vehicle.name != entrance.name and entrance.touches(vehicle):
                yield f"A vehicle in the dock {vehicle.name} is in the way of {entrance.name}."


def _transports(
    docks: list[Place], objects: list[Footprint], trip: VehicleTrip
) -> Iterator[PlannedTransport | str]:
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
                yield f"No vehicle can drive from the dock {start.name} to {end.name}."
                continue
            areas = start.area, end.area
            length = distances[end.name] + 2 * APPROACH_DISTANCE
            # The fleet manager selects the docks, so the plan uses the longest way.
            lengths[areas] = max(lengths.get(areas, 0.0), length)
    for (start_area, end_area), length in lengths.items():
        yield PlannedTransport(start_area, end_area, round(trip.duration(length), 1))


def fleet_of(
    factory: Factory, manager: FleetManagerEntry, places: Iterable[Place], objects: list[Footprint]
) -> Fleet | FileProblems:
    """Return the vehicles of a factory, or the reasons why they cannot do their work."""
    trip = factory.planned_times.vehicle_trip
    if trip is None:
        return FileProblems(("The factory has vehicles, but no planned time for vehicle_trip.",))
    docks = [place for place in places if place.type == "dock"]
    if problems := (*_wrong_entries(factory), *_wrong_positions(docks, objects)):
        return FileProblems(problems)
    transports = list(_transports(docks, objects, trip))
    if problems := tuple(item for item in transports if isinstance(item, str)):
        return FileProblems(problems)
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
