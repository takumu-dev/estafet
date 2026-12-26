"""The steps of the parts in the machines, and what goes wrong in them."""

from collections import Counter
from collections.abc import Collection
from dataclasses import dataclass
from typing import Protocol

from estafet_common.problems_file import Problem

from estafet_world.refusals import MachineIsEmpty, UnknownName


class Places(Protocol):
    """The places of a world."""

    def part_in_place(self, name: str) -> str | UnknownName | None:
        """Return the name of the part in a place."""


@dataclass(frozen=True, slots=True)
class ProcessProblem:
    """What is different from the plan in one step. The standard values change nothing."""

    extra_seconds: float = 0.0
    rejected: bool = False


class Processes:
    """Counts the steps of each part, and knows the planned problem of each step."""

    def __init__(
        self, machines: Collection[str], places: Places, problems: Collection[Problem]
    ) -> None:
        """Use the places of a world. The place in a machine has the name of the machine."""
        self._machines = machines
        self._places = places
        self._problems = {
            (problem.part, problem.step): ProcessProblem(problem.extra_seconds, problem.rejected)
            for problem in problems
        }
        self._steps = Counter[str]()
        self._started: dict[int, ProcessProblem] = {}

    def start(self, machine: str, order: int) -> ProcessProblem | UnknownName | MachineIsEmpty:
        """Start the next step of the part in a machine. A known order starts no new step."""
        if order in self._started:
            return self._started[order]
        part = self._places.part_in_place(machine) if machine in self._machines else None
        if machine not in self._machines or isinstance(part, UnknownName):
            return UnknownName("machine", machine)
        if part is None:
            return MachineIsEmpty(machine)
        self._steps[part] += 1
        problem = self._problems.get((part, self._steps[part]), ProcessProblem())
        self._started[order] = problem
        return problem
