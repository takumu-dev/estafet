"""The parts that arrive during the run."""

from pathlib import Path
from typing import Any

import pytest
from estafet_launcher.testing import FactoryFiles


@pytest.fixture
def files(tmp_path: Path) -> FactoryFiles:
    return FactoryFiles(tmp_path, "three-shapes")


def test_without_arrivals_all_parts_are_there_at_the_start(files: FactoryFiles) -> None:
    assert files.start() == 0

    assert [part.arrival for part in files.run().parts] == [None, None, None]


def test_the_run_has_the_time_when_a_part_arrives(files: FactoryFiles) -> None:
    files.scenario["arrivals"] = [{"part": "C1", "time": 45}, {"part": "A1", "time": 12.5}]

    assert files.start() == 0

    assert {part.name: part.arrival for part in files.run().parts} == {
        "A1": 12.5,
        "B1": None,
        "C1": 45,
    }


@pytest.mark.parametrize(
    ("arrivals", "problem"),
    [
        (
            [{"part": "A2", "time": 5}],
            "The run has no part A2, but the scenario has a time when it arrives.",
        ),
        (
            [{"part": "A1", "time": 5}, {"part": "A1", "time": 6}],
            "The part A1 arrives more than one time in the scenario.",
        ),
        (
            [{"part": part, "time": 5} for part in ("A1", "B1", "C1")],
            "No part is in the factory at the start.",
        ),
        (
            [{"part": "A1", "time": 0}],
            ("three-shapes.yaml, $.arrivals[0].time: 0 is less than or equal to the minimum of 0"),
        ),
        (
            [{"part": "A1"}],
            "three-shapes.yaml, $.arrivals[0]: 'time' is a required property",
        ),
    ],
)
def test_an_arrival_that_does_not_fit_to_the_run_stops_the_start(
    files: FactoryFiles,
    capsys: pytest.CaptureFixture[str],
    arrivals: list[dict[str, Any]],
    problem: str,
) -> None:
    files.scenario["arrivals"] = arrivals

    assert files.start() == 1

    assert capsys.readouterr().err.splitlines() == [problem]
