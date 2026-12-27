"""Checks a factory and a scenario before the start. Each problem is one sentence."""

from collections import Counter
from collections.abc import Iterator
from itertools import combinations

from estafet_common.arm_kinematics import reaches
from estafet_common.run_file import RunFile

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
_SIMULATED_ARMS = {"arm-grpc", "arm-ros2"}
_SIMULATED_MACHINES = {"cnc-opcua", "inspection"}
_SIMULATED_FLEET_MANAGERS = {"fleet"}


def _names(run: RunFile) -> Iterator[str]:
    names = Counter(
        [arm.name for arm in run.arms]
        + [place.name for place in run.places]
        + [part.name for part in run.parts]
        # Each row of places is one object in the 3D world.
        + [row.name for row in rows(run.places)]
        + ([run.fleet.manager.name] if run.fleet else [])
        + [vehicle.name for vehicle in (run.fleet.vehicles if run.fleet else ())]
    )
    yield from (f"The name {name} is not unique." for name, count in names.items() if count > 1)
    yield from (f"The name {name} is reserved." for name in sorted(_RESERVED_NAMES & set(names)))


def _plugins(run: RunFile) -> Iterator[str]:
    for kind, devices, known in (
        ("arm", run.arms, _SIMULATED_ARMS),
        ("machine", run.machines, _SIMULATED_MACHINES),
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
    for one, other in combinations(footprints(run.arms, run.machines, run.places), 2):
        if one.touches(other):
            yield f"The objects {one.name} and {other.name} touch each other."
    for arm in run.arms:
        for place in run.places:
            if place.area == arm.area and not reaches(place.x - arm.x, place.y - arm.y, place.z):
                yield f"The place {place.name} is out of the reach of {arm.name}."


def _programs(scenario: Scenario, run: RunFile) -> Iterator[str]:
    programs = {(program.machine_type, program.number) for program in run.programs}
    steps = {(step.machine_type, step.program) for part in run.parts for step in part.steps}
    for machine_type, number in sorted(steps - programs):
        yield f"The scenario {scenario.name} has no time for the program {machine_type}/{number}."


def _ways(factory: Factory, scenario: Scenario, run: RunFile) -> Iterator[str]:
    """Check the full way of each part, through all areas."""
    area_of = {place.name: place.area for place in run.places}
    # How many waiting places each area needs at one time: for the parts that start there, and for
    # those that come from a different area.
    needed = Counter(area_of[part.start] for part in run.parts)
    # All parts of one type that start in one area have the same way.
    parts = Counter((part.type, area_of[part.start]) for part in run.parts)
    for (type_name, start), count in parts.items():
        areas = way(type_name, start, factory, scenario)
        if isinstance(areas, NoWay):
            yield from areas.problems
        elif areas[-1] != start:
            needed[areas[-1]] += count
    places = Counter(place.area for place in run.places if place.type == "waiting")
    for area, count in needed.items():
        if count > places[area]:
            yield (
                f"The area {area} has {places[area]} waiting places, but the parts that start and "
                f"end there need {count}."
            )


def find_problems(factory: Factory, scenario: Scenario, run: RunFile) -> list[str]:
    """Return why a run is not possible. The list is empty when the run can start."""
    return [
        *_names(run),
        *_plugins(run),
        *_models(run),
        *_layout(run),
        *_programs(scenario, run),
        *_ways(factory, scenario, run),
    ]
