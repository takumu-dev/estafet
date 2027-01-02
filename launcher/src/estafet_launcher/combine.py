"""Combines a factory and a scenario into the data of one run."""

from dataclasses import dataclass

from estafet_common.run_file import Obstacle, Program, RunFile

from estafet_launcher.checks import factory_problems, parts_in
from estafet_launcher.device_programs import DevicePrograms
from estafet_launcher.equipment import equipment_of
from estafet_launcher.fleet import NoFleet, fleet_of
from estafet_launcher.input_files import Factory, FileProblems, Products, Scenario


@dataclass(frozen=True, slots=True)
class RunLabel:
    """What identifies a run, and what makes it possible to do the run again."""

    run: str
    version: str
    seed: int


@dataclass(frozen=True, slots=True)
class RunInput:
    """What people wrote for a run."""

    factory: Factory
    scenario: Scenario
    products: Products


def combine(label: RunLabel, files: RunInput, programs: DevicePrograms) -> RunFile | FileProblems:
    """Return the data of the run, or all reasons why the files do not fit together."""
    factory, scenario, products = files.factory, files.scenario, files.products
    equipment = equipment_of(factory, products.part_types)
    fleet = fleet_of(factory, equipment)
    parts = parts_in(factory, equipment, scenario, products)
    problems = (
        *(problem.text for problem in factory_problems(factory, equipment, fleet, programs)),
        *(parts.problems if isinstance(parts, FileProblems) else ()),
    )
    if problems or isinstance(fleet, NoFleet) or isinstance(parts, FileProblems):
        return FileProblems(problems)
    return RunFile(
        run=label.run,
        version=label.version,
        seed=label.seed,
        factory_file=factory.text,
        products_file=products.text,
        scenario_file=scenario.text,
        factory=factory.name,
        scenario=scenario.name,
        planned_arm_move=factory.planned_times.arm_move,
        longest_delay=factory.longest_delay,
        arms=equipment.arms,
        machines=equipment.machines,
        storage_robots=equipment.storage_robots,
        places=equipment.places,
        programs=tuple(
            Program(machine_type, int(number), duration)
            for machine_type, times in products.programs.items()
            for number, duration in times.items()
        ),
        time_limits=products.time_limits,
        parts=parts,
        obstacles=tuple(Obstacle(item.name, item.corners) for item in equipment.footprints),
        fleet=fleet,
    )
