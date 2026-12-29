"""Combines a factory and a scenario into the data of one run."""

import math
from dataclasses import dataclass

from estafet_common.run_file import (
    Arm,
    Fleet,
    Machine,
    Obstacle,
    Part,
    Place,
    Program,
    RunFile,
    Step,
    StorageRobot,
)
from estafet_common.vehicle_shape import TRAY_HEIGHT

from estafet_launcher.arrivals import arrival_times
from estafet_launcher.checks import find_problems
from estafet_launcher.device_programs import DevicePrograms
from estafet_launcher.fleet import dock_name, fleet_of
from estafet_launcher.footprints import Footprint, footprints
from estafet_launcher.input_files import (
    AreaEntry,
    ArmEntry,
    DeviceEntry,
    Factory,
    FileProblems,
    MachineEntry,
    PlacesEntry,
    Scenario,
    StorageEntry,
)
from estafet_launcher.storage_rack import (
    cells_of,
    lane_center,
    rack_refusal,
    storage_places,
    transfer_names,
    turn_of,
)
from estafet_launcher.ways import start_areas

# The height of all surfaces where parts stand.
SURFACE_HEIGHT = 0.45
# The distance between the centers of two places in a row. The open fingers need this space.
PLACE_DISTANCE = 0.15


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
    places += [
        Place(
            name=dock_name(name, dock.name),
            area=name,
            type="dock",
            x=dock.position[0],
            y=dock.position[1],
            z=TRAY_HEIGHT,
            # The vehicle looks from the front side to the back side.
            turn=math.radians(dock.turn) + math.pi / 2,
        )
        for dock in area.docks
    ]
    if area.storage is not None:
        places += storage_places(name, area.storage)
    return places


def _accepted_types(entry: DeviceEntry, scenario: Scenario) -> tuple[str, ...]:
    return tuple(
        name for name, kind in scenario.types.items() if entry.accepts.refusal(kind) is None
    )


def _arm(area: str, entry: ArmEntry, scenario: Scenario) -> Arm:
    return Arm(
        name=entry.name,
        area=area,
        plugin=entry.plugin,
        vendor=entry.vendor,
        model=entry.model,
        address=entry.address,
        settings=entry.settings,
        accepted_types=_accepted_types(entry, scenario),
        x=entry.position[0],
        y=entry.position[1],
    )


def _machine(area: str, entry: MachineEntry, scenario: Scenario) -> Machine:
    return Machine(
        name=entry.name,
        area=area,
        plugin=entry.plugin,
        vendor=entry.vendor,
        model=entry.model,
        address=entry.address,
        settings=entry.settings,
        accepted_types=_accepted_types(entry, scenario),
        type=entry.type,
    )


def _storage_robot(
    area: str, storage: StorageEntry, planned_move: float, scenario: Scenario
) -> StorageRobot:
    entry = storage.robot
    x, y = lane_center(storage)
    incoming, outgoing = transfer_names(storage)
    return StorageRobot(
        name=entry.name,
        area=area,
        plugin=entry.plugin,
        vendor=entry.vendor,
        model=entry.model,
        address=entry.address,
        settings=entry.settings,
        accepted_types=tuple(
            name
            for name in _accepted_types(entry, scenario)
            if rack_refusal(scenario.types[name]) is None
        ),
        x=x,
        y=y,
        turn=turn_of(storage),
        incoming=incoming,
        outgoing=outgoing,
        cells=cells_of(storage),
        planned_move=planned_move,
    )


def _storage_robots(
    factory: Factory, scenario: Scenario
) -> tuple[StorageRobot, ...] | FileProblems:
    racks = [(name, area.storage) for name, area in factory.areas.items() if area.storage]
    planned_move = factory.planned_times.storage_move
    if not racks:
        return ()
    if planned_move is None:
        return FileProblems(
            ("The factory has a storage rack, but no planned time for storage_move.",)
        )
    return tuple(_storage_robot(name, storage, planned_move, scenario) for name, storage in racks)


def _step(text: str) -> Step:
    machine_type, number = text.split("/")
    return Step(machine_type, int(number))


def _parts(scenario: Scenario, factory: Factory, places: list[Place]) -> list[Part] | FileProblems:
    problems = [
        f"The part type {name} has no {what}."
        for name in scenario.parts
        for what, known in (("route", scenario.routes), ("shape", scenario.types))
        if name not in known
    ]
    if problems:
        return FileProblems(tuple(problems))
    arrivals = arrival_times(scenario)
    if isinstance(arrivals, FileProblems):
        return arrivals

    free = list(places)
    parts = []
    areas_for = {name: start_areas(scenario.routes[name], factory) for name in scenario.parts}
    # A part type with only one possible area comes first, so that no other type takes its places.
    for type_name in sorted(scenario.parts, key=lambda name: (len(areas_for[name]), name)):
        count, areas = scenario.parts[type_name], areas_for[type_name]
        kind, route = scenario.types[type_name], scenario.routes[type_name]
        for number in range(1, count + 1):
            start = next(
                (place for place in free if place.type == route.start and place.area in areas),
                None,
            )
            if start is None:
                return FileProblems((f"The factory has not enough {route.start} places.",))
            free.remove(start)
            name = f"{type_name}{number}"
            parts.append(
                Part(
                    name=name,
                    type=type_name,
                    shape=kind.shape,
                    length=kind.size[0],
                    width=kind.size[1],
                    height=kind.size[2],
                    material=kind.material,
                    mass=kind.mass,
                    start=start.name,
                    steps=tuple(_step(text) for text in route.steps),
                    end_type=route.end,
                    arrival=arrivals.get(name),
                )
            )
    return parts


def _fleet(
    factory: Factory, places: list[Place], objects: list[Footprint]
) -> Fleet | FileProblems | None:
    if factory.fleet_manager is None:
        return None
    return fleet_of(factory, factory.fleet_manager, places, objects)


def combine(
    label: RunLabel, factory: Factory, scenario: Scenario, programs: DevicePrograms
) -> RunFile | FileProblems:
    """Return the data of the run, or the reasons why the two files do not fit together."""
    places = [place for name, area in factory.areas.items() for place in _places(name, area)]
    parts = _parts(scenario, factory, places)
    if isinstance(parts, FileProblems):
        return parts
    arms = tuple(_arm(name, area.arm, scenario) for name, area in factory.areas.items())
    machines = tuple(
        _machine(name, machine, scenario)
        for name, area in factory.areas.items()
        for machine in area.machines
    )
    storage_robots = _storage_robots(factory, scenario)
    if isinstance(storage_robots, FileProblems):
        return storage_robots
    objects = footprints(arms, machines, storage_robots, places)
    fleet = _fleet(factory, places, objects)
    if isinstance(fleet, FileProblems):
        return fleet
    run = RunFile(
        run=label.run,
        version=label.version,
        seed=label.seed,
        factory_file=factory.text,
        scenario_file=scenario.text,
        factory=factory.name,
        scenario=scenario.name,
        planned_arm_move=factory.planned_times.arm_move,
        longest_delay=factory.longest_delay,
        arms=arms,
        machines=machines,
        storage_robots=storage_robots,
        places=tuple(places),
        programs=tuple(
            Program(machine_type, int(number), duration)
            for machine_type, times in scenario.programs.items()
            for number, duration in times.items()
        ),
        time_limits=scenario.time_limits,
        parts=tuple(parts),
        obstacles=tuple(Obstacle(item.name, item.corners) for item in objects),
        fleet=fleet,
    )
    problems = find_problems(factory, scenario, run, programs)
    return FileProblems(tuple(problems)) if problems else run
