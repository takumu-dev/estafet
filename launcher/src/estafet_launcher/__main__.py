"""Writes the run file, the 3D world and the Compose file for one run."""

import argparse
import sys
from collections.abc import Iterable
from pathlib import Path

from estafet_launcher.combine import RunLabel, combine
from estafet_launcher.compose_file import compose_file
from estafet_launcher.detailed_models import DetailedModels
from estafet_launcher.device_programs import DevicePrograms
from estafet_launcher.input_files import FileProblems, read_factory, read_scenario
from estafet_launcher.installed_plugins import WrongPlugins, checksums, installed_plugins
from estafet_launcher.planned_problems import planned_problems
from estafet_launcher.window_layout import window_layout
from estafet_launcher.world_model import world_model

_LARGEST_SEED = 2**31 - 1
# With less speed than in the real factory, the programs stop waiting for the slow movements. With
# more than the largest speed, nobody tested if the arms hold all parts.
_SMALLEST_SPEED = 1.0
_LARGEST_SPEED = 2.0


def _show(problems: FileProblems) -> int:
    for problem in problems.problems:
        print(problem, file=sys.stderr)  # noqa: T201 - this is the output of the command
    return 1


def _warn(plugins: Iterable[str]) -> None:
    for plugin in plugins:
        print(  # noqa: T201 - this is the output of the command
            f"Warning: The plugin {plugin} is not a part of Estafet, and it has all rights of the "
            "scheduler. Use only plugins from people whom you trust.",
            file=sys.stderr,
        )


def _seed(text: str) -> int:
    """Read a seed. Gazebo and all programs can use the numbers in this range."""
    seed = int(text)
    if not 1 <= seed <= _LARGEST_SEED:
        message = f"{seed} is not between 1 and {_LARGEST_SEED}"
        raise argparse.ArgumentTypeError(message)
    return seed


def _speed(text: str) -> float:
    """Read the speed of the 3D world."""
    speed = float(text)
    if not _SMALLEST_SPEED <= speed <= _LARGEST_SPEED:
        message = f"{text} is not between {_SMALLEST_SPEED:g} and {_LARGEST_SPEED:g}"
        raise argparse.ArgumentTypeError(message)
    return speed


def main(arguments: list[str] | None = None) -> int:
    """Write the files, or show why this is not possible. Return the exit code."""
    parser = argparse.ArgumentParser(prog="estafet-launcher", description=__doc__)
    parser.add_argument("scenario", help="the name of a file in scenarios/, without .yaml")
    parser.add_argument("--factory", help="a different factory than the one in the scenario")
    parser.add_argument("--run", required=True, help="the name of the run")
    parser.add_argument("--version", required=True, help="the version of the programs")
    parser.add_argument("--seed", type=_seed, default=1, help="the start value for random numbers")
    parser.add_argument("--fast", action="store_true", help="calculate the movements, without 3D")
    parser.add_argument(
        "--speed", type=_speed, default=1.0, help="the speed of the 3D world, 1 is real time"
    )
    parser.add_argument("--root", type=Path, default=Path(), help="the folder of the repository")
    parser.add_argument("--output", type=Path, required=True, help="the folder for the files")
    options = parser.parse_args(arguments)
    api_folder: Path = options.root / "api"

    scenario = read_scenario(options.root / f"scenarios/{options.scenario}.yaml", api_folder)
    if isinstance(scenario, FileProblems):
        return _show(scenario)
    factory_name = options.factory or scenario.factory
    factory = read_factory(options.root / f"factories/{factory_name}.yaml", api_folder)
    if isinstance(factory, FileProblems):
        return _show(factory)
    plugin_folder = options.root / "plugins"
    installed = installed_plugins(plugin_folder, factory, api_folder)
    if isinstance(installed, WrongPlugins):
        return _show(FileProblems(tuple(problem.text for problem in installed.problems)))
    programs = DevicePrograms(installed)
    run = combine(RunLabel(options.run, options.version, options.seed), factory, scenario, programs)
    if isinstance(run, FileProblems):
        return _show(run)
    problems = planned_problems(scenario, run.parts)
    if isinstance(problems, FileProblems):
        return _show(problems)

    _warn(installed)
    output: Path = options.output
    output.mkdir(parents=True, exist_ok=True)
    if installed:
        (output / "plugins.txt").write_text(checksums(plugin_folder, installed), encoding="utf-8")
    (output / "run.json").write_text(run.to_json(), encoding="utf-8")
    (output / "problems.json").write_text(problems.to_json(), encoding="utf-8")
    if not options.fast:
        detailed = DetailedModels(options.root / "models")
        (output / "world.sdf").write_text(
            world_model(run, detailed, options.speed), encoding="utf-8"
        )
        (output / "window.config").write_text(window_layout(run), encoding="utf-8")
    speed = None if options.fast else options.speed
    (output / "compose.yaml").write_text(
        compose_file(run, programs.images(factory), speed), encoding="utf-8"
    )
    return 0


if __name__ == "__main__":
    sys.exit(main())
