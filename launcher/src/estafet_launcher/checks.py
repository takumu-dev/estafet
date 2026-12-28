"""Checks a factory and a scenario before the start. Each problem is one sentence."""

from collections import Counter
from collections.abc import Iterator
from itertools import combinations

from estafet_common.arm_kinematics import reaches
from estafet_common.run_file import PlaceType, RunFile

from estafet_launcher.footprints import footprints, rows
from estafet_launcher.input_files import Factory, Scenario
from estafet_launcher.machine_models import MACHINE_MODELS
from estafet_launcher.ways import NoWay, way

# The Compose file and the 3D world use these names for other things.
_RESERVED_NAMES = {
    "floor",
    "scheduler",
    "vehicle-broker",
    "window",
    "world",
    "world-clock",
    "world-link",
}

# The start command builds these programs. Each one simulates the devices for one plugin of the
# scheduler, and has the name of this plugin.
_SIMULATED_ARMS = {"arm-grpc", "arm-ros2", "arm-text"}
_SIMULATED_MACHINES = {"cnc-opcua", "inspection", "wash-modbus"}
_SIMULATED_STORAGE_ROBOTS = {"storage-soap"}
_SIMULATED_FLEET_MANAGERS = {"fleet"}


def _names(run: RunFile) -> Iterator[str]:
    names = Counter(
        [arm.name for arm in run.arms]
        # A rack and the table with its transfer places are also objects in the 3D world.
        + [f"{robot.name}{end}" for robot in run.storage_robots for end in ("", "-rack", "-table")]
        + [place.name for place in run.places]
        + [part.name for part in run.parts]
        # Each row of places is one object in the 3D world.
        + [row.name for row in rows(run.places)]
        + ([run.fleet.manager.name] if run.fleet else [])
        + [vehicle.name for vehicle in run.vehicles]
    )
    yield from (f"The name {name} is not unique." for name, count in names.items() if count > 1)
    yield from (f"The name {name} is reserved." for name in sorted(_RESERVED_NAMES & set(names)))


def _plugins(run: RunFile) -> Iterator[str]:
    for kind, devices, known in (
        ("arm", run.arms, _SIMULATED_ARMS),
        ("machine", run.machines, _SIMULATED_MACHINES),
        ("storage robot", run.storage_robots, _SIMULATED_STORAGE_ROBOTS),
        ("fleet manager", [run.fleet.manager] if run.fleet else [], _SIMULATED_FLEET_MANAGERS),
    ):
        for device in devices:
            if device.plugin not in known:
                yield (
                    f"{device.name}: The start command has no simulated {kind} for the plugin "
                    f"{device.plugin}."
                )


def _models(run: RunFile) -> Iterator[str]:
    for machine in run.machines:
        if machine.type not in MACHINE_MODELS:
            yield (
                f"{machine.name}: The 3D world has no model for the machine type {machine.type}, "
                f"only for {', '.join(MACHINE_MODELS)}."
            )


def _layout(run: RunFile) -> Iterator[str]:
    objects = footprints(run.arms, run.machines, run.storage_robots, run.places)
    for one, other in combinations(objects, 2):
        if one.touches(other):
            yield f"The objects {one.name} and {other.name} touch each other."
    # Only the storage robot goes to the cells.
    places = [place for place in run.places if place.type != "storage"]
    for arm in run.arms:
        for place in places:
            if place.area == arm.area and not reaches(place.x - arm.x, place.y - arm.y, place.z):
                yield f"The place {place.name} is out of the reach of {arm.name}."


def _programs(scenario: Scenario, run: RunFile) -> Iterator[str]:
    programs = {(program.machine_type, program.number) for program in run.programs}
    steps = {(step.machine_type, step.program) for part in run.parts for step in part.steps}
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


def _ways(factory: Factory, scenario: Scenario, run: RunFile) -> Iterator[str]:
    """Check the full way of each part, through all areas."""
    area_of = {place.name: place.area for place in run.places}
    # How many places of each type each area needs at one time: for the parts that start there, and
    # for those that come from a place of a different type or area.
    needed = Counter[tuple[str, PlaceType]]()
    # All parts of one type that start in one area have the same way.
    parts = Counter((part.type, area_of[part.start]) for part in run.parts)
    for (type_name, start), count in parts.items():
        areas = way(type_name, start, factory, scenario)
        if isinstance(areas, NoWay):
            yield from areas.problems
            continue
        route = scenario.routes[type_name]
        # A part that ends where it starts needs only one place.
        for area, kind in {(start, route.start), (areas[-1], route.end)}:
            needed[area, kind] += count
    places = Counter((place.area, place.type) for place in run.places)
    for (area, place_type), count in needed.items():
        available = places[area, place_type]
        if count > available:
            yield (
                f"The area {area} has {available} {place_type} places, but the parts that start "
                f"and end there need {count}."
            )


def find_problems(factory: Factory, scenario: Scenario, run: RunFile) -> list[str]:
    """Return why a run is not possible. The list is empty when the run can start."""
    return [
        *_names(run),
        *_plugins(run),
        *_models(run),
        *_layout(run),
        *_programs(scenario, run),
        *_time_limits(scenario),
        *_ways(factory, scenario, run),
    ]
