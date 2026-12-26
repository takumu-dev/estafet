"""Combines a factory and a scenario into the data of one run."""

import math
from collections import Counter
from dataclasses import dataclass

from estafet_common.run_file import Arm, Machine, Part, Place, Program, RunFile, Step

from estafet_launcher.input_files import (
    AreaEntry,
    ArmEntry,
    Factory,
    FileProblems,
    MachineEntry,
    PlacesEntry,
    Scenario,
)

# The height of all surfaces where parts stand.
SURFACE_HEIGHT = 0.45
# The distance between the centers of two places in a row. The open fingers need this space.
PLACE_DISTANCE = 0.15
# The Compose file and the 3D world use these names for other things.
_RESERVED_NAMES = {"floor", "scheduler", "window", "world", "world-clock", "world-link"}

# The start command builds these programs. Each one simulates the devices for one plugin of the
# scheduler, and has the name of this plugin.
_SIMULATED_ARMS = {"arm-grpc"}
_SIMULATED_MACHINES = {"inspection"}


@dataclass(frozen=True, slots=True)
class RunLabel:
    """What identifies a run, and what makes it possible to do the run again."""

    run: str
    version: str
    seed: int


def _row(area: str, row: PlacesEntry) -> list[Place]:
    turn = math.radians(row.turn)
    places = []
    for index in range(row.count):
        offset = (index - (row.count - 1) / 2) * PLACE_DISTANCE
        places.append(
            Place(
                name=f"{row.name}-{index + 1}",
                area=area,
                type=row.type,
                x=row.position[0] + offset * math.cos(turn),
                y=row.position[1] + offset * math.sin(turn),
                z=SURFACE_HEIGHT,
                # A part points from the front side to the back side.
                turn=turn + math.pi / 2,
            )
        )
    return places


def _places(name: str, area: AreaEntry) -> list[Place]:
    places = [place for row in area.places for place in _row(name, row)]
    places += [
        Place(
            name=machine.name,
            area=name,
            type="machine",
            x=machine.position[0],
            y=machine.position[1],
            z=SURFACE_HEIGHT,
            turn=math.radians(machine.turn) + math.pi / 2,
        )
        for machine in area.machines
    ]
    return places


def _arm(area: str, entry: ArmEntry) -> Arm:
    return Arm(
        name=entry.name,
        area=area,
        plugin=entry.plugin,
        vendor=entry.vendor,
        model=entry.model,
        address=entry.address,
        settings=entry.settings,
        x=entry.position[0],
        y=entry.position[1],
    )


def _machine(area: str, entry: MachineEntry) -> Machine:
    return Machine(
        name=entry.name,
        area=area,
        plugin=entry.plugin,
        vendor=entry.vendor,
        model=entry.model,
        address=entry.address,
        settings=entry.settings,
        type=entry.type,
    )


def _step(text: str) -> Step:
    machine_type, number = text.split("/")
    return Step(machine_type, int(number))


def _parts(scenario: Scenario, places: list[Place]) -> list[Part] | FileProblems:
    problems = [
        f"The part type {name} has no {what}."
        for name in scenario.parts
        for what, known in (("route", scenario.routes), ("shape", scenario.types))
        if name not in known
    ]
    if problems:
        return FileProblems(tuple(problems))

    free = {"waiting": [place.name for place in places if place.type == "waiting"]}
    parts = []
    for type_name, count in sorted(scenario.parts.items()):
        kind, route = scenario.types[type_name], scenario.routes[type_name]
        for number in range(1, count + 1):
            if not free[route.start]:
                return FileProblems((f"The factory has not enough {route.start} places.",))
            parts.append(
                Part(
                    name=f"{type_name}{number}",
                    type=type_name,
                    shape=kind.shape,
                    length=kind.size[0],
                    width=kind.size[1],
                    height=kind.size[2],
                    material=kind.material,
                    mass=kind.mass,
                    start=free[route.start].pop(0),
                    steps=tuple(_step(text) for text in route.steps),
                    end_type=route.end,
                )
            )
    return parts


def _problems(factory: Factory, scenario: Scenario, run: RunFile) -> list[str]:
    names = Counter(
        [arm.name for arm in run.arms]
        + [place.name for place in run.places]
        + [part.name for part in run.parts]
        # Each row of places is one object in the 3D world.
        + [row.name for area in factory.areas.values() for row in area.places]
    )
    problems = [f"The name {name} is not unique." for name, count in names.items() if count > 1]
    problems += [f"The name {name} is reserved." for name in sorted(_RESERVED_NAMES & set(names))]
    problems += [
        f"{device.name}: The start command has no simulated {kind} for the plugin {device.plugin}."
        for kind, devices, known in (
            ("arm", run.arms, _SIMULATED_ARMS),
            ("machine", run.machines, _SIMULATED_MACHINES),
        )
        for device in devices
        if device.plugin not in known
    ]
    programs = {(program.machine_type, program.number) for program in run.programs}
    machine_types = {machine.type for machine in run.machines}
    for step in sorted(
        {step for part in run.parts for step in part.steps},
        key=lambda step: (step.machine_type, step.program),
    ):
        if (step.machine_type, step.program) not in programs:
            problems.append(
                f"The scenario {scenario.name} has no time for the program "
                f"{step.machine_type}/{step.program}."
            )
        if step.machine_type not in machine_types:
            problems.append(f"The factory {factory.name} has no {step.machine_type} machine.")
    return problems


def combine(label: RunLabel, factory: Factory, scenario: Scenario) -> RunFile | FileProblems:
    """Return the data of the run, or the reasons why the two files do not fit together."""
    places = [place for name, area in factory.areas.items() for place in _places(name, area)]
    parts = _parts(scenario, places)
    if isinstance(parts, FileProblems):
        return parts
    run = RunFile(
        run=label.run,
        version=label.version,
        seed=label.seed,
        factory_file=factory.text,
        scenario_file=scenario.text,
        factory=factory.name,
        scenario=scenario.name,
        planned_arm_move=factory.planned_times.arm_move,
        arms=tuple(_arm(name, area.arm) for name, area in factory.areas.items()),
        machines=tuple(
            _machine(name, machine)
            for name, area in factory.areas.items()
            for machine in area.machines
        ),
        places=tuple(places),
        programs=tuple(
            Program(machine_type, int(number), duration)
            for machine_type, times in scenario.programs.items()
            for number, duration in times.items()
        ),
        parts=tuple(parts),
    )
    problems = _problems(factory, scenario, run)
    return FileProblems(tuple(problems)) if problems else run
