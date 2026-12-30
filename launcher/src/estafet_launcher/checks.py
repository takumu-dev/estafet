"""Checks a factory, and then a factory with a scenario. Each problem is one sentence.

The start command and the visual editor use the same checks.
"""

from collections import Counter
from collections.abc import Iterable, Iterator, Sequence
from itertools import combinations

from estafet_common.arm_kinematics import reaches
from estafet_common.run_file import Fleet, Part, Place, PlaceType

from estafet_launcher.device_programs import DevicePrograms
from estafet_launcher.equipment import Equipment
from estafet_launcher.fleet import NoFleet
from estafet_launcher.footprints import rows
from estafet_launcher.input_files import Factory, FileProblems, Scenario
from estafet_launcher.machine_models import MACHINE_MODELS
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


def _names(factory: Factory, equipment: Equipment) -> Iterator[FactoryProblem]:
    names = Counter(
        [arm.name for arm in equipment.arms]
        # A rack and the table with its transfer places are also objects in the 3D world.
        + [
            f"{robot.name}{end}"
            for robot in equipment.storage_robots
            for end in ("", "-rack", "-table")
        ]
        # The place in a machine has the name of the machine. A part has a large letter in its name,
        # so it never has the name of an object.
        + [place.name for place in equipment.places]
        # Each row of places is one object in the 3D world.
        + [row.name for row in rows(equipment.places)]
        + ([factory.fleet_manager.name] if factory.fleet_manager else [])
        + [vehicle.name for vehicle in factory.vehicles]
    )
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


def _programs(scenario: Scenario, parts: Iterable[Part]) -> Iterator[str]:
    programs = {
        (machine_type, int(number))
        for machine_type, times in scenario.programs.items()
        for number in times
    }
    steps = {(step.machine_type, step.program) for part in parts for step in part.steps}
    for machine_type, number in sorted(steps - programs):
        yield f"The scenario {scenario.name} has no time for the program {machine_type}/{number}."


def _time_limits(scenario: Scenario) -> Iterator[str]:
    pairs = Counter((limit.after, limit.before) for limit in scenario.time_limits)
    for (after, before), count in pairs.items():
        if count > 1:
            yield f"The scenario {scenario.name} has {count} time limits from {after} to {before}."
        for machine_type in sorted({after, before} - set(scenario.programs)):
            yield (
                f"The time limit from {after} to {before} has the machine type {machine_type}, but "
                f"the scenario {scenario.name} has no programs for it."
            )
    for limit in scenario.time_limits:
        if limit.maximum < limit.planned:
            yield (
                f"The time limit from {limit.after} to {limit.before} has a maximum of "
                f"{limit.maximum:g} s, which is less than the planned {limit.planned:g} s."
            )


def _ways(
    factory: Factory, scenario: Scenario, places: Iterable[Place], run_parts: Iterable[Part]
) -> Iterator[str]:
    """Check the full way of each part, through all areas."""
    area_of = {place.name: place.area for place in places}
    # How many places of each type each area needs at one time: for the parts that start there, and
    # for those that come from a place of a different type or area.
    needed = Counter[tuple[str, PlaceType]]()
    # All parts of one type that start in one area have the same way.
    parts = Counter((part.type, area_of[part.start]) for part in run_parts)
    for (type_name, start), count in parts.items():
        areas = way(type_name, start, factory, scenario)
        if isinstance(areas, NoWay):
            yield from areas.problems
            continue
        route = scenario.routes[type_name]
        # A part that ends where it starts needs only one place.
        for area, kind in {(start, route.start), (areas[-1], route.end)}:
            needed[area, kind] += count
    existing = Counter((place.area, place.type) for place in places)
    for (area, place_type), count in needed.items():
        available = existing[area, place_type]
        if count > available:
            yield (
                f"The area {area} has {available} {place_type} places, but the parts that start "
                f"and end there need {count}."
            )


def scenario_problems(
    factory: Factory,
    scenario: Scenario,
    places: Sequence[Place],
    parts: tuple[Part, ...] | FileProblems,
) -> list[str]:
    """Return why a factory cannot do a scenario. Other scenarios can be possible."""
    limits = _time_limits(scenario)
    if isinstance(parts, FileProblems):
        return [*parts.problems, *limits]
    return [
        *_programs(scenario, parts),
        *limits,
        *_ways(factory, scenario, places, parts),
    ]
