"""Checks a factory, and then a factory with a scenario. Each problem is one sentence.

The start command and the visual editor use the same checks.
"""

from collections import Counter
from collections.abc import Iterable, Iterator
from itertools import combinations

from estafet_common.arm_kinematics import reaches
from estafet_common.run_file import Fleet, Part, Place, PlaceType

from estafet_launcher.device_programs import DevicePrograms
from estafet_launcher.equipment import Equipment
from estafet_launcher.fleet import NoFleet
from estafet_launcher.footprints import rows
from estafet_launcher.input_files import (
    Factory,
    FileProblems,
    Products,
    Scenario,
    WrongValue,
    problems_in,
)
from estafet_launcher.machine_models import MACHINE_MODELS
from estafet_launcher.orders import OrderedPart, ordered_parts
from estafet_launcher.parts import parts_of
from estafet_launcher.problems import FactoryProblem
from estafet_launcher.ways import NoWay, way

# The Compose file and the 3D world use these names for other things.
_RESERVED_NAMES = {
    "floor",
    "scheduler",
    "vehicle-broker",
    "web-proxy",
    "window",
    "world",
    "world-clock",
    "world-link",
    "world-problems",
}


def _object_names(factory: Factory, equipment: Equipment) -> list[str]:
    return (
        [arm.name for arm in equipment.arms]
        # A rack and the table with its transfer places are also objects in the 3D world.
        + [
            f"{robot.name}{end}"
            for robot in equipment.storage_robots
            for end in ("", "-rack", "-table")
        ]
        # The place in a machine has the name of the machine.
        + [place.name for place in equipment.places]
        # Each row of places is one object in the 3D world.
        + [row.name for row in rows(equipment.places)]
        + ([factory.fleet_manager.name] if factory.fleet_manager else [])
        + [vehicle.name for vehicle in factory.vehicles]
    )


def _names(factory: Factory, equipment: Equipment) -> Iterator[FactoryProblem]:
    names = Counter(_object_names(factory, equipment))
    for name, count in names.items():
        if count > 1:
            yield FactoryProblem(f"The name {name} is not unique.", (name,))
    for name in sorted(_RESERVED_NAMES & set(names)):
        yield FactoryProblem(f"The name {name} is reserved.", (name,))


def _models(equipment: Equipment) -> Iterator[FactoryProblem]:
    for machine in equipment.machines:
        if machine.type not in MACHINE_MODELS:
            yield FactoryProblem(
                f"{machine.name}: The 3D world has no model for the machine type {machine.type}, "
                f"only for {', '.join(MACHINE_MODELS)}.",
                (machine.name,),
            )


def _addresses(factory: Factory) -> Iterator[FactoryProblem]:
    """Find two entries for the same device. Then two machines would do the work of one."""
    for (_, one), (_, other) in combinations(factory.devices, 2):
        if (one.plugin, one.address, one.settings) == (other.plugin, other.address, other.settings):
            yield FactoryProblem(
                f"The devices {one.name} and {other.name} have the same address {one.address}.",
                (one.name, other.name),
            )


def _layout(equipment: Equipment) -> Iterator[FactoryProblem]:
    for one, other in combinations(equipment.footprints, 2):
        if one.touches(other):
            yield FactoryProblem(
                f"The objects {one.name} and {other.name} touch each other.",
                (one.name, other.name),
            )
    # Only the storage robot goes to the cells.
    places = [place for place in equipment.places if place.type != "storage"]
    for arm in equipment.arms:
        for place in places:
            if place.area == arm.area and not reaches(place.x - arm.x, place.y - arm.y, place.z):
                yield FactoryProblem(
                    f"The place {place.name} is out of the reach of {arm.name}.", (place.name,)
                )


def _storage_times(factory: Factory) -> Iterator[FactoryProblem]:
    if factory.planned_times.storage_move is not None:
        return
    racks = tuple(area.storage.name for area in factory.areas.values() if area.storage)
    if racks:
        yield FactoryProblem(
            "The factory has a storage rack, but no planned time for storage_move.", racks
        )


def factory_problems(
    factory: Factory, equipment: Equipment, fleet: Fleet | NoFleet | None, programs: DevicePrograms
) -> list[FactoryProblem]:
    """Return why no run is possible in a factory. The list is empty for a correct factory."""
    return [
        *_names(factory, equipment),
        *programs.missing(factory),
        *_models(equipment),
        *_addresses(factory),
        *_layout(equipment),
        *_storage_times(factory),
        *(fleet.problems if isinstance(fleet, NoFleet) else ()),
    ]


def factory_hints(
    factory: Factory, equipment: Equipment, programs: DevicePrograms
) -> Iterator[str]:
    """Find what can be a problem in some runs. The start command does not refuse the factory."""
    if all(place.type != "reject" for place in equipment.places):
        yield (
            "The factory has no reject place, so a run ends with an error when a part is rejected."
        )
    for kind, device in factory.devices:
        # The scheduler can have more plugins than those of the simulated devices.
        if not programs.has_plugin(kind, device.plugin):
            yield (
                f"{device.name}: The editor does not know the plugin {device.plugin} for a {kind}. "
                "If the scheduler does not have it, the run does not start."
            )


def _stock_places(scenario: Scenario, places: Iterable[Place]) -> Iterator[WrongValue]:
    """Compare all pieces of the stock with the places. No order has to use a piece."""
    existing = Counter[PlaceType](place.type for place in places)
    needed = Counter[PlaceType]()
    for material in scenario.stock:
        stock = scenario.stock_of(material)
        needed[stock.place] += stock.count
    for kind, pieces in needed.items():
        if pieces > existing[kind]:
            text = f"{pieces} pieces need {kind} places, but the factory has only {existing[kind]}."
            yield WrongValue("$.stock", text)


def _part_names(
    factory: Factory, equipment: Equipment, ordered: Iterable[OrderedPart]
) -> Iterator[str]:
    """Find the parts that have the name of an object in the 3D world."""
    names = set(_object_names(factory, equipment))
    for part in ordered:
        if part.name in names:
            yield f"The factory has an object with the name of the part {part.name}."


def _ways(
    factory: Factory, places: Iterable[Place], ordered: Iterable[OrderedPart], parts: Iterable[Part]
) -> Iterator[str]:
    """Check the full way of each part, through all areas."""
    area_of = {place.name: place.area for place in places}
    routes = {part.name: part.route for part in ordered}
    # How many places of each type each area needs at one time: for the parts that start there, and
    # for those that come from a place of a different type or area.
    needed = Counter[tuple[str, PlaceType]]()
    # All parts that have the same route and start in one area have the same way.
    groups = Counter((routes[part.name], area_of[part.start]) for part in parts)
    # Two routes of one part type can have the same problem.
    problems = dict[str, None]()
    for (route, start), count in groups.items():
        areas = way(route, start, factory)
        if isinstance(areas, NoWay):
            problems |= dict.fromkeys(areas.problems)
            continue
        # A part that ends where it starts needs only one place.
        for area, kind in {(start, route.start), (areas[-1], route.end)}:
            needed[area, kind] += count
    yield from problems
    existing = Counter((place.area, place.type) for place in places)
    for (area, place_type), count in needed.items():
        available = existing[area, place_type]
        if count > available:
            yield (
                f"The area {area} has {available} {place_type} places, but the parts that start "
                f"and end there need {count}."
            )


def parts_in(
    factory: Factory, equipment: Equipment, scenario: Scenario, products: Products
) -> tuple[Part, ...] | FileProblems:
    """Return the parts of a run, or why the factory cannot do the scenario.

    Other scenarios can be possible in the same factory.
    """
    ordered = ordered_parts(scenario, products)
    if isinstance(ordered, FileProblems):
        return ordered
    if wrong := tuple(_stock_places(scenario, equipment.places)):
        return problems_in(scenario.file, wrong)
    parts = parts_of(ordered, factory, equipment.places)
    if isinstance(parts, FileProblems):
        return parts
    problems = (
        *_part_names(factory, equipment, ordered),
        *_ways(factory, equipment.places, ordered, parts),
    )
    return FileProblems(problems) if problems else parts
