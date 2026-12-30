"""Combines a factory and a scenario into the data of one run."""

from dataclasses import dataclass

from estafet_common.run_file import Obstacle, Program, RunFile

from estafet_launcher.checks import factory_problems, scenario_problems
from estafet_launcher.device_programs import DevicePrograms
from estafet_launcher.equipment import equipment_of
from estafet_launcher.fleet import NoFleet, fleet_of
from estafet_launcher.input_files import Factory, FileProblems, Scenario
from estafet_launcher.parts import parts_of


@dataclass(frozen=True, slots=True)
class RunLabel:
    """What identifies a run, and what makes it possible to do the run again."""

    run: str
    version: str
    seed: int


def combine(
    label: RunLabel, factory: Factory, scenario: Scenario, programs: DevicePrograms
) -> RunFile | FileProblems:
    """Return the data of the run, or all reasons why the two files do not fit together."""
    equipment = equipment_of(factory, scenario.types)
    fleet = fleet_of(factory, equipment)
    parts = parts_of(scenario, factory, equipment.places)
    problems = (
        *(problem.text for problem in factory_problems(factory, equipment, fleet, programs)),
        *scenario_problems(factory, scenario, equipment.places, parts),
    )
    if problems or isinstance(fleet, NoFleet) or isinstance(parts, FileProblems):
        return FileProblems(problems)
    return RunFile(
        run=label.run,
        version=label.version,
        seed=label.seed,
        factory_file=factory.text,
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
            for machine_type, times in scenario.programs.items()
            for number, duration in times.items()
        ),
        time_limits=scenario.time_limits,
        parts=parts,
        obstacles=tuple(Obstacle(item.name, item.corners) for item in equipment.footprints),
        fleet=fleet,
    )
