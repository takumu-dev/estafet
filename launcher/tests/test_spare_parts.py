"""The spare parts, which a person can release during the run."""

from pathlib import Path
from typing import Any

import pytest
from estafet_launcher.testing import FactoryFiles


@pytest.fixture
def files(tmp_path: Path) -> FactoryFiles:
    return FactoryFiles(tmp_path, "bay")


def _starts(files: FactoryFiles) -> dict[str, str]:
    return {part.name: part.start for part in files.run().parts}


def test_without_spare_parts_no_part_is_a_spare_part(files: FactoryFiles) -> None:
    assert files.start() == 0

    assert [part.is_spare for part in files.run().parts] == [False, False]


def test_the_spare_parts_have_the_next_numbers_of_their_types(files: FactoryFiles) -> None:
    files.scenario["parts"] = {"A": 2, "B": 1}
    files.scenario["spare_parts"] = {"A": 2, "B": 1}

    assert files.start() == 0

    assert {part.name: part.is_spare for part in files.run().parts} == {
        "A1": False,
        "A2": False,
        "B1": False,
        "A3": True,
        "A4": True,
        "B2": True,
    }
    assert all(part.arrival is None for part in files.run().parts)


def test_the_spare_parts_do_not_change_the_places_of_the_other_parts(files: FactoryFiles) -> None:
    files.scenario["parts"] = {"A": 2, "B": 2}
    assert files.start() == 0
    before = _starts(files)
    files.scenario["spare_parts"] = {"A": 1, "B": 1}

    assert files.start() == 0

    after = _starts(files)
    assert before.items() <= after.items()
    assert len(set(after.values())) == 6


def test_a_type_can_have_only_spare_parts(files: FactoryFiles) -> None:
    files.scenario["parts"] = {"A": 1}
    files.scenario["spare_parts"] = {"B": 1}

    assert files.start() == 0

    assert {part.name: part.is_spare for part in files.run().parts} == {"A1": False, "B1": True}


@pytest.mark.parametrize(
    ("changes", "problem"),
    [
        ({"spare_parts": {"X": 1}}, "The part type X has no route."),
        ({"spare_parts": {"A": 14}}, "The factory has not enough bay places."),
        (
            {"spare_parts": {"A": 1}, "arrivals": [{"part": "A2", "time": 5}]},
            "The part A2 is a spare part, so the scenario cannot have a time when it arrives.",
        ),
        (
            {"spare_parts": {"A": -1}},
            "bay.yaml, $.spare_parts.A: -1 is less than the minimum of 0",
        ),
    ],
)
def test_spare_parts_that_do_not_fit_to_the_run_stop_the_start(
    files: FactoryFiles,
    capsys: pytest.CaptureFixture[str],
    changes: dict[str, Any],
    problem: str,
) -> None:
    files.scenario |= changes

    assert files.start() == 1

    assert problem in capsys.readouterr().err.splitlines()
