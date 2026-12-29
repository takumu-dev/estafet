"""What people can do in the visual editor. The checks are those of the start command."""

from collections.abc import Iterator
from dataclasses import dataclass, replace
from pathlib import Path

import yaml

from estafet_launcher.checks import factory_hints, factory_problems, scenario_problems
from estafet_launcher.device_programs import DevicePrograms, Product
from estafet_launcher.editor.factory_folder import STANDARD_FACTORY, FactoryFolder, NotSaved
from estafet_launcher.editor.floor import FloorObject, floor_objects
from estafet_launcher.equipment import Equipment, equipment_of
from estafet_launcher.fleet import fleet_of
from estafet_launcher.input_files import (
    Factory,
    FileProblems,
    WrongContents,
    parse_factory,
    read_scenario,
)
from estafet_launcher.installed_plugins import installed_plugins, usable_plugins
from estafet_launcher.parts import parts_of
from estafet_launcher.planned_problems import planned_problems
from estafet_launcher.problems import FactoryProblem

_FIRST_LINE = (
    "# The factory editor wrote this file. api/factory-file/factory.schema.json explains it.\n"
)
# JavaScript has all whole numbers only up to this one.
_LARGEST_NUMBER = 2**53 - 1


@dataclass(frozen=True, slots=True)
class FactorySummary:
    """A factory in the list of all factories."""

    name: str
    is_read_only: bool


@dataclass(frozen=True, slots=True)
class OpenFactory:
    """A factory file. The contents are None when the editor cannot use it."""

    name: str
    is_read_only: bool
    revision: str
    content: dict[str, object] | None
    problems: tuple[str, ...] = ()


@dataclass(frozen=True, slots=True)
class FactoryError:
    """An error with all positions in the factory file that have it."""

    text: str
    paths: tuple[str, ...] = ()


@dataclass(frozen=True, slots=True)
class ScenarioCheck:
    """Why a factory cannot do a scenario. Without a problem, it can."""

    name: str
    problems: tuple[str, ...]


@dataclass(frozen=True, slots=True)
class FactoryCheck:
    """What the checks found."""

    errors: tuple[FactoryError, ...]
    hints: tuple[str, ...] = ()
    objects: tuple[FloorObject, ...] = ()
    scenarios: tuple[ScenarioCheck, ...] = ()


@dataclass(frozen=True, slots=True)
class SaveResult:
    """The new revision of the file, or why the factory was not saved."""

    revision: str | None
    errors: tuple[FactoryError, ...] = ()


def _text_of(content: object) -> str | None:
    """Return the text of the factory file, or None when a value is too deep inside others."""
    try:
        # A list or an object without others in it is on one line, as in the standard factory.
        lines: str = yaml.safe_dump(
            content, sort_keys=False, allow_unicode=True, width=100, default_flow_style=None
        )
    except RecursionError:
        return None
    return _FIRST_LINE + lines


def _large_numbers(value: object) -> Iterator[int]:
    """Find the whole numbers that JavaScript would change."""
    match value:
        case dict():
            for item in value.values():
                yield from _large_numbers(item)
        case list():
            for item in value:
                yield from _large_numbers(item)
        case int() if abs(value) > _LARGEST_NUMBER:
            yield value
        case _:
            pass


def _error(problem: FactoryProblem, objects: tuple[FloorObject, ...]) -> FactoryError:
    paths = [item.path for item in objects if item.names.intersection(problem.objects)]
    if problem.area is not None:
        paths.append(f"$.areas.{problem.area}")
    return FactoryError(problem.text, tuple(paths))


class FactoryEditor:
    """Reads, checks and saves the factories of a copy of the repository."""

    def __init__(self, root: Path) -> None:
        """Use the folder of the repository."""
        self._api_folder = root / "api"
        self._plugin_folder = root / "plugins"
        self._scenario_folder = root / "scenarios"
        self._factories = FactoryFolder(root / "factories", self._api_folder)

    def factories(self) -> list[FactorySummary]:
        """Return all factories."""
        return [FactorySummary(name, name == STANDARD_FACTORY) for name in self._factories.names()]

    def open(self, name: str) -> OpenFactory | None:
        """Return one factory, or None when there is no factory with this name."""
        file = self._factories.read(name)
        if file is None:
            return None
        opened = OpenFactory(name, name == STANDARD_FACTORY, file.revision, None)
        if isinstance(file.content, FileProblems):
            return replace(opened, problems=file.content.problems)
        for number in _large_numbers(file.content):
            problem = (
                f"{name}.yaml has the number {number}. It is too large for the web page. Use a "
                "text editor for this file."
            )
            return replace(opened, problems=(problem,))
        return replace(opened, content=file.content)

    def products(self) -> tuple[Product, ...]:
        """Return all products that people can put into a factory."""
        return DevicePrograms(usable_plugins(self._plugin_folder, self._api_folder)).products

    def check(self, content: object) -> FactoryCheck:
        """Check the contents of a factory file, and return all errors."""
        text = _text_of(content)
        return self._check_text(text)

    def save(self, name: str, content: object, revision: str | None) -> SaveResult:
        """Save a factory under a name, but only without an error.

        The revision is the one of the file that the user changed, or None for a new file.
        """
        if refusal := self._factories.refusal(name):
            return SaveResult(None, (FactoryError(refusal.reason),))
        # The name in the file is the name of the file.
        named = {**content, "name": name} if isinstance(content, dict) else content
        text = _text_of(named)
        errors = self._check_text(text).errors
        if errors or text is None:
            return SaveResult(None, errors)
        saved = self._factories.write(name, text, revision)
        if isinstance(saved, NotSaved):
            return SaveResult(None, (FactoryError(saved.reason),))
        return SaveResult(saved)

    def _check_text(self, text: str | None) -> FactoryCheck:
        """Check the text that a save writes, and that the start command then reads."""
        if text is None:
            return FactoryCheck((FactoryError("The factory has too many levels.", ("$",)),))
        factory = parse_factory(text, self._api_folder)
        if isinstance(factory, WrongContents):
            return FactoryCheck(
                tuple(FactoryError(value.text, (value.path,)) for value in factory.values)
            )
        installed = installed_plugins(self._plugin_folder, factory, self._api_folder)
        if isinstance(installed, FileProblems):
            wrong_plugins, installed = installed.problems, {}
        else:
            wrong_plugins = ()
        equipment = equipment_of(factory, {})
        fleet = fleet_of(factory, equipment)
        programs = DevicePrograms(installed)
        problems = factory_problems(factory, equipment, fleet, programs)
        objects = tuple(floor_objects(factory))
        return FactoryCheck(
            errors=(
                *(FactoryError(problem) for problem in wrong_plugins),
                *(_error(problem, objects) for problem in problems),
            ),
            hints=tuple(factory_hints(factory, equipment, programs)),
            objects=objects,
            scenarios=tuple(self._scenarios(factory, equipment)),
        )

    def _scenarios(self, factory: Factory, equipment: Equipment) -> Iterator[ScenarioCheck]:
        for path in sorted(self._scenario_folder.glob("*.yaml")):
            scenario = read_scenario(path, self._api_folder)
            if isinstance(scenario, FileProblems):
                yield ScenarioCheck(path.stem, scenario.problems)
                continue
            parts = parts_of(scenario, factory, equipment.places)
            problems = scenario_problems(factory, scenario, equipment.places, parts)
            if not isinstance(parts, FileProblems):
                planned = planned_problems(scenario, parts)
                problems += planned.problems if isinstance(planned, FileProblems) else ()
            yield ScenarioCheck(path.stem, tuple(problems))
