"""Reads which parts of a scenario arrive during the run."""

from collections import Counter

from estafet_launcher.input_files import FileProblems, Scenario


def arrival_times(scenario: Scenario) -> dict[str, float] | FileProblems:
    """Return when each part arrives, or the reasons why the times do not fit to the parts.

    A part that is in the factory at the start has no time.
    """
    names = {name for type_name in scenario.parts for name in scenario.part_names(type_name)}
    spare_names = {
        name for type_name in scenario.spare_parts for name in scenario.spare_part_names(type_name)
    }
    entries = Counter(entry.part for entry in scenario.arrivals)
    problems = [
        f"The part {part} is a spare part, so the scenario cannot have a time when it arrives."
        if part in spare_names
        else f"The run has no part {part}, but the scenario has a time when it arrives."
        for part in entries
        if part not in names
    ]
    problems += [
        f"The part {part} arrives more than one time in the scenario."
        for part, count in entries.items()
        if count > 1
    ]
    if names and names <= entries.keys():
        problems.append("No part is in the factory at the start.")
    if problems:
        return FileProblems(tuple(problems))
    return {entry.part: entry.time for entry in scenario.arrivals}
