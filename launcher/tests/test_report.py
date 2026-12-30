"""The report of a run in 3D: the plan, the actual run and the simple rule, and the limits."""

import json
import sqlite3
from contextlib import closing
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any

import pytest
from estafet_launcher.report.__main__ import main

_TABLES = """
  CREATE TABLE run (
    name TEXT, version TEXT, factory TEXT, scenario TEXT, state TEXT, started_at REAL, ended_at REAL
  );
  CREATE TABLE plan (
    number INTEGER, total_seconds REAL, late_processes INTEGER, rejected_parts INTEGER,
    rule_total_seconds REAL, rule_late_processes INTEGER, rule_rejected_parts INTEGER
  );
  CREATE TABLE process (device TEXT, previous_device TEXT, seconds_since_previous REAL);
"""


def _line(program: str, message: str) -> str:
    entry = {"time": "2026-12-30T07:31:03Z", "program": program, "message": message}
    return f"{program}-1        | {json.dumps(entry)}\n"


@dataclass
class _Run:
    """A run folder with the files that the report reads. The test changes it."""

    folder: Path
    state: str = "done"
    seconds: float = 3780.0
    waits: list[tuple[str, str | None, float | None]] = field(default_factory=list)
    log: list[str] = field(
        default_factory=lambda: [
            "Building the images ...\n",
            _line("world", "The speed of the 3D world is 0.512, and the setting is 1."),
            _line("world", "The average speed of the 3D world was 0.998, and the setting is 1."),
        ]
    )

    def report(self) -> int:
        with closing(sqlite3.connect(self.folder / "run-1.sqlite")) as history, history:
            history.executescript(_TABLES)
            history.execute(
                "INSERT INTO run VALUES ('run-1', '0.2.0+abc', 'standard', 'full-run', ?, 2.0, ?)",
                (self.state, 2.0 + self.seconds),
            )
            history.execute("INSERT INTO plan VALUES (1, 3810.0, 0, 0, 4506.0, 3, 4)")
            history.execute("INSERT INTO plan VALUES (2, 900.0, 1, 1, NULL, NULL, NULL)")
            history.executemany("INSERT INTO process VALUES (?, ?, ?)", self.waits)
        run_file: dict[str, Any] = {
            "machines": [{"name": "cnc-1", "type": "cnc"}, {"name": "wash-1", "type": "wash"}],
            "time_limits": [{"after": "cnc", "before": "wash", "planned": 480.0, "maximum": 600.0}],
        }
        (self.folder / "run.json").write_text(json.dumps(run_file), encoding="utf-8")
        (self.folder / "start.log").write_text("".join(self.log), encoding="utf-8")
        return main([str(self.folder)])


@pytest.fixture
def run(tmp_path: Path) -> _Run:
    return _Run(tmp_path)


def test_the_report_compares_the_plan_the_actual_run_and_the_simple_rule(
    run: _Run, capsys: pytest.CaptureFixture[str]
) -> None:
    assert run.report() == 0

    output = capsys.readouterr()
    assert output.out.splitlines() == [
        "Scenario `full-run`, factory `standard`, version 0.2.0+abc:",
        "",
        "|                | First plan   | Actual run   | Simple rule  |",
        "| -------------- | ------------ | ------------ | ------------ |",
        "| Total time     | 63.5 minutes | 63.0 minutes | 75.1 minutes |",
        "| Late processes | 0            | 0            | 3            |",
        "| Rejected parts | 0            | 0            | 4            |",
        "",
        "The average speed of the 3D world was 0.998 of real time.",
    ]
    assert output.err == ""


def test_a_run_can_need_a_little_more_time_than_the_first_plan(run: _Run) -> None:
    run.seconds = 4190.0

    assert run.report() == 0


def test_a_longer_run_is_an_error(run: _Run, capsys: pytest.CaptureFixture[str]) -> None:
    run.seconds = 4229.1

    assert run.report() == 1

    output = capsys.readouterr()
    assert "70.5 minutes" in output.out
    assert output.err == (
        "The run needed 11.00% more time than the first plan, and the limit is 10%.\n"
    )


def test_a_slow_3d_world_is_an_error(run: _Run, capsys: pytest.CaptureFixture[str]) -> None:
    run.log[-1] = _line(
        "world", "The average speed of the 3D world was 0.949, and the setting is 1."
    )

    assert run.report() == 1

    assert capsys.readouterr().err == (
        "The average speed of the 3D world was 0.949 of real time, and the limit is 0.95.\n"
    )


def test_a_rejected_part_is_an_error(run: _Run, capsys: pytest.CaptureFixture[str]) -> None:
    run.log.append(_line("scheduler", "The part B1 goes to the reject place: It waited too long"))

    assert run.report() == 1

    output = capsys.readouterr()
    assert "| Rejected parts | 0            | 1            | 4            |" in output.out
    assert output.err == "The run rejected 1 of its parts, and the limit is 0.\n"


def test_only_a_wait_above_the_planned_time_of_its_limit_makes_a_process_late(
    run: _Run, capsys: pytest.CaptureFixture[str]
) -> None:
    run.waits = [
        ("cnc-1", None, None),
        ("wash-1", "cnc-1", 480.0),
        ("wash-1", "cnc-1", 480.5),
        ("cnc-1", "wash-1", 2000.0),
    ]

    assert run.report() == 0

    assert (
        "| Late processes | 0            | 1            | 3            |" in capsys.readouterr().out
    )


def test_a_run_that_did_not_end_has_no_report(
    run: _Run, capsys: pytest.CaptureFixture[str]
) -> None:
    run.state = "failed"

    assert run.report() == 1

    output = capsys.readouterr()
    assert output.out == ""
    assert output.err == "The run is not complete. Its state is: failed.\n"


def test_a_log_without_the_average_speed_has_no_report(
    run: _Run, capsys: pytest.CaptureFixture[str]
) -> None:
    del run.log[-1]

    assert run.report() == 1

    assert capsys.readouterr().err == (
        "The file start.log does not have the average speed of the 3D world.\n"
    )


def test_a_folder_without_a_run_has_no_report(
    tmp_path: Path, capsys: pytest.CaptureFixture[str]
) -> None:
    assert main([str(tmp_path)]) == 1

    assert "must have one SQLite file" in capsys.readouterr().err
