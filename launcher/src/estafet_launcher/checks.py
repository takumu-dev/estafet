"""Checks a factory and a scenario before the start. Each problem is one sentence."""

from collections import Counter
from collections.abc import Iterator, Sequence
from itertools import combinations

from estafet_common.arm_kinematics import reaches
from estafet_common.run_file import Part, Place, RunFile

from estafet_launcher.footprints import footprints, rows
from estafet_launcher.input_files import AreaEntry, DeviceEntry, Factory, Scenario
from estafet_launcher.machine_models import MACHINE_MODELS

# The Compose file and the 3D world use these names for other things.
_RESERVED_NAMES = {"floor", "scheduler", "window", "world", "world-clock", "world-link"}

# The start command builds these programs. Each one simulates the devices for one plugin of the
# scheduler, and has the name of this plugin.
_SIMULATED_ARMS = {"arm-grpc", "arm-ros2"}
_SIMULATED_MACHINES = {"cnc-opcua", "inspection"}


def _names(run: RunFile) -> Iterator[str]:
    names = Counter(
        [arm.name for arm in run.arms]
        + [place.name for place in run.places]
        + [part.name for part in run.parts]
        # Each row of places is one object in the 3D world.
        + [row.name for row in rows(run)]
    )
    yield from (f"The name {name} is not unique." for name, count in names.items() if count > 1)
    yield from (f"The name {name} is reserved." for name in sorted(_RESERVED_NAMES & set(names)))


def _plugins(run: RunFile) -> Iterator[str]:
    for kind, devices, known in (
        ("arm", run.arms, _SIMULATED_ARMS),
        ("machine", run.machines, _SIMULATED_MACHINES),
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
    for one, other in combinations(footprints(run), 2):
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


def _refusals(part_type: str, devices: Sequence[DeviceEntry], scenario: Scenario) -> str | None:
    """Return why no device accepts a part type, or None if one of them does."""
    refusals = {
        device.name: device.accepts.refusal(scenario.types[part_type]) for device in devices
    }
    if None in refusals.values():
        return None
    return "; ".join(f"{name}: {reason}" for name, reason in refusals.items())


def _route(part: Part, area_name: str, area: AreaEntry, scenario: Scenario) -> Iterator[str]:
    """Check the way of a part. Without vehicles, a part stays in the area where it starts."""
    if (reason := _refusals(part.type, [area.arm], scenario)) is not None:
        yield f"No arm in the area {area_name} accepts the part type {part.type} ({reason})."
    for machine_type in sorted({step.machine_type for step in part.steps}):
        machines = [machine for machine in area.machines if machine.type == machine_type]
        if not machines:
            yield (
                f"The area {area_name} has no {machine_type} machine for the part type {part.type}."
            )
        elif (reason := _refusals(part.type, machines, scenario)) is not None:
            yield (
                f"No {machine_type} machine in the area {area_name} accepts the part type "
                f"{part.type} ({reason})."
            )


def _routes(factory: Factory, scenario: Scenario, run: RunFile) -> Iterator[str]:
    places: dict[str, Place] = {place.name: place for place in run.places}
    # All parts of one type in one area have the same way.
    parts = {(part.type, places[part.start].area): part for part in run.parts}
    for (_, area), part in parts.items():
        yield from _route(part, area, factory.areas[area], scenario)


def find_problems(factory: Factory, scenario: Scenario, run: RunFile) -> list[str]:
    """Return why a run is not possible. The list is empty when the run can start."""
    return [
        *_names(run),
        *_plugins(run),
        *_models(run),
        *_layout(run),
        *_programs(scenario, run),
        *_routes(factory, scenario, run),
    ]
