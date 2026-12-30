"""Reads what goes wrong in a run. Only the world program gets this, and not the scheduler."""

from collections import Counter
from collections.abc import Iterable, Iterator

from estafet_common.problems_file import Problem, ProblemsFile
from estafet_common.run_file import Part, Step

from estafet_launcher.input_files import FileProblems, ProblemEntry, Scenario

_INSPECTION = "inspection"


def _wrong(entry: ProblemEntry, steps: dict[str, tuple[Step, ...]]) -> Iterator[str]:
    if entry.part not in steps:
        yield f"The run has no part {entry.part}, but the scenario has a problem for it."
    elif entry.step > len(steps[entry.part]):
        yield (
            f"The route of the part {entry.part} has no step {entry.step}, but the scenario has a "
            "problem for it."
        )
    elif entry.inspection and steps[entry.part][entry.step - 1].machine_type != _INSPECTION:
        yield f"The step {entry.step} of the part {entry.part} is not an inspection."


def planned_problems(scenario: Scenario, parts: Iterable[Part]) -> ProblemsFile | FileProblems:
    """Return the problems of a run, or the reasons why they do not fit to its parts."""
    steps = {part.name: part.steps for part in parts}
    wrong = [reason for entry in scenario.problems for reason in _wrong(entry, steps)]
    entries = Counter((entry.part, entry.step) for entry in scenario.problems)
    wrong += [
        f"The step {step} of the part {part} has more than one problem in the scenario."
        for (part, step), count in entries.items()
        if count > 1
    ]
    if wrong:
        return FileProblems(tuple(wrong))
    return ProblemsFile(
        tuple(
            Problem(
                part=entry.part,
                step=entry.step,
                extra_seconds=entry.extra_seconds,
                rejected=entry.inspection == "rejected",
            )
            for entry in scenario.problems
        )
    )
