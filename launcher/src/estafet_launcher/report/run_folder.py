"""Reads the result of a run from the files in its folder."""

import json
import re
import sqlite3
from collections.abc import Iterable, Iterator
from contextlib import closing
from pathlib import Path

from estafet_common.run_file import RunFile, RunFileError, read_run_file

from estafet_launcher.input_files import FileProblems
from estafet_launcher.report.run_result import Outcome, RunResult

# The output of the start command. The speed of the 3D world and the rejected parts are only there.
LOG_FILE = "start.log"

_AVERAGE_SPEED = re.compile(r"The average speed of the 3D world was ([0-9.]+),")
_REJECTED_PART = re.compile(r"The part \S+ goes to the reject place:")


def _messages(log: str, program: str) -> Iterator[str]:
    """Return the messages of one program. Each of its lines has a JSON object after its name."""
    for line in log.splitlines():
        _, start, rest = line.partition("{")
        try:
            entry = json.loads(start + rest)
        except json.JSONDecodeError:
            continue  # Docker and the start command also write lines, and they are not JSON.
        if entry.get("program") == program:
            yield entry["message"]


def _late_processes(history: sqlite3.Connection, run_file: RunFile) -> int:
    """Count the processes that started after the planned time of their time limit."""
    machine_types = {machine.name: machine.type for machine in run_file.machines}
    planned = {(limit.after, limit.before): limit.planned for limit in run_file.time_limits}
    waits: Iterable[tuple[str, str, float]] = history.execute(
        "SELECT previous_device, device, seconds_since_previous FROM process"
        " WHERE seconds_since_previous IS NOT NULL"
    )
    return sum(
        seconds > planned.get((machine_types[previous], machine_types[device]), float("inf"))
        for previous, device, seconds in waits
    )


def read_run(folder: Path) -> RunResult | FileProblems:
    """Return the result of the run, or why the folder has no complete run in 3D."""
    histories = list(folder.glob("*.sqlite"))
    if len(histories) != 1:
        return FileProblems((f"The folder {folder} must have one SQLite file with a run.",))
    run_file = read_run_file(folder / "run.json")
    if isinstance(run_file, RunFileError):
        return FileProblems((f"The run file is not correct: {run_file.reason}",))
    try:
        log = (folder / LOG_FILE).read_text(encoding="utf-8")
    except OSError as error:
        return FileProblems((f"The output of the start command is missing: {error}",))

    address = f"{histories[0].resolve().as_uri()}?mode=ro"
    with closing(sqlite3.connect(address, uri=True)) as history:
        scenario, factory, version, state, actual_seconds = history.execute(
            "SELECT scenario, factory, version, state, ended_at - started_at FROM run"
        ).fetchone()
        if state != "done":
            return FileProblems((f"The run is not complete. Its state is: {state}.",))
        plan = history.execute(
            "SELECT total_seconds, late_processes, rejected_parts,"
            " rule_total_seconds, rule_late_processes, rule_rejected_parts, stopped_by_time"
            " FROM plan WHERE number = 1"
        ).fetchone()
        errors = history.execute(
            "SELECT planner_error FROM plan WHERE planner_error IS NOT NULL ORDER BY number"
        ).fetchall()
        late = _late_processes(history, run_file)

    speeds = [
        float(found[1])
        for message in _messages(log, "world")
        if (found := _AVERAGE_SPEED.match(message))
    ]
    if not speeds:
        return FileProblems(
            (f"The file {LOG_FILE} does not have the average speed of the 3D world.",)
        )
    rejected = sum(
        _REJECTED_PART.match(message) is not None for message in _messages(log, "scheduler")
    )
    return RunResult(
        scenario=scenario,
        factory=factory,
        version=version,
        first_plan=Outcome(*plan[:3]),
        actual=Outcome(actual_seconds, late, rejected),
        simple_rule=Outcome(*plan[3:6]),
        world_speed=speeds[-1],
        planner_errors=tuple(error for (error,) in errors),
        is_search_complete=not plan[6],
    )
