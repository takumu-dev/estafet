"""The bay, where parts come into the factory and leave it."""

import math
import shutil
from collections.abc import Callable
from pathlib import Path
from typing import Any

import pytest
import yaml
from estafet_common.run_file import RunFile, read_run_file
from estafet_launcher.__main__ import main

ROOT = Path(__file__).parents[2]


class Files:
    """The factory and the scenario of a test. A test changes them before the start."""

    def __init__(self, root: Path) -> None:
        self._root = root
        self.factory = self._read("factories/standard.yaml")
        self.scenario = self._read("scenarios/bay.yaml")

    @property
    def bay(self) -> dict[str, Any]:
        """The area with the bay."""
        area: dict[str, Any] = self.factory["areas"]["bay"]
        return area

    def start(self) -> int:
        """Write the files, and return the exit code of the start command."""
        for name, content in (
            ("factories/standard.yaml", self.factory),
            ("scenarios/bay.yaml", self.scenario),
        ):
            (self._root / name).write_text(yaml.safe_dump(content), encoding="utf-8")
        output = f"--output={self._root}/run"
        return main(["bay", f"--root={self._root}", output, "--run=r", "--version=0"])

    def run(self) -> RunFile:
        """Return the run file that the start command wrote."""
        run = read_run_file(self._root / "run/run.json")
        assert isinstance(run, RunFile)
        return run

    def _read(self, name: str) -> dict[str, Any]:
        content: dict[str, Any] = yaml.safe_load((self._root / name).read_text(encoding="utf-8"))
        return content


@pytest.fixture
def files(tmp_path: Path) -> Files:
    for folder in ("api", "factories", "scenarios"):
        shutil.copytree(ROOT / folder, tmp_path / folder)
    return Files(tmp_path)


def test_the_bay_has_15_places_that_point_away_from_the_arm(files: Files) -> None:
    assert files.start() == 0

    run = files.run()
    [arm] = [arm for arm in run.arms if arm.area == "bay"]
    places = [place for place in run.places if place.type == "bay"]
    assert (arm.vendor, arm.model, arm.plugin) == ("Grumholt", "300", "arm-text")
    assert len({place.name for place in places}) == 15
    assert {place.area for place in places} == {"bay"}
    for place in places:
        away = (place.x - arm.x) * math.cos(place.turn) + (place.y - arm.y) * math.sin(place.turn)
        assert away > 0.5


def test_the_parts_start_in_the_bay_and_can_end_there_or_in_the_rack(files: Files) -> None:
    assert files.start() == 0

    assert [(part.name, part.start, part.end_type) for part in files.run().parts] == [
        ("A1", "bay-left-1", "bay"),
        ("B1", "bay-left-2", "storage"),
    ]


def test_a_part_that_starts_at_a_waiting_place_does_not_start_in_the_bay(files: Files) -> None:
    files.scenario["routes"]["A"]["start"] = "waiting"

    assert files.start() == 0

    assert files.run().parts[0].start == "rack-1"


def _without_bay(files: Files) -> None:
    files.bay["places"] = []


def _without_bay_at_the_end(files: Files) -> None:
    _without_bay(files)
    files.scenario["routes"]["A"]["start"] = "waiting"
    files.scenario["parts"] = {"A": 1}


def _with_a_weak_arm(files: Files) -> None:
    files.bay["arm"]["accepts"]["max_mass"] = 0.3
    files.scenario["routes"]["A"]["start"] = "waiting"
    files.scenario["parts"] = {"A": 1}


def _with_too_few_places_at_the_end(files: Files) -> None:
    files.bay["places"] = [{"name": "bay-back", "type": "bay", "count": 2, "position": [0.0, 0.6]}]
    files.scenario["routes"]["A"]["start"] = "waiting"
    files.scenario["parts"] = {"A": 3}


@pytest.mark.parametrize(
    ("change", "problem"),
    [
        (_without_bay, "The factory has not enough bay places."),
        (_without_bay_at_the_end, "The factory has no bay for the part type A."),
        (
            _with_a_weak_arm,
            (
                "No arm in the area bay accepts the part type A "
                "(arm-3: the mass 0.4 kg is more than 0.3 kg)."
            ),
        ),
        (
            _with_too_few_places_at_the_end,
            "The area bay has 2 bay places, but the parts that start and end there need 3.",
        ),
    ],
)
def test_a_bay_that_does_not_fit_to_the_parts_stops_the_start(
    files: Files,
    capsys: pytest.CaptureFixture[str],
    change: Callable[[Files], None],
    problem: str,
) -> None:
    change(files)

    assert files.start() == 1

    assert capsys.readouterr().err.splitlines() == [problem]
