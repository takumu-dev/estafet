"""The bay, where parts come into the factory and leave it."""

import math
from collections.abc import Callable
from pathlib import Path
from typing import Any

import pytest
from estafet_launcher.testing import FactoryFiles


class Files(FactoryFiles):
    """The files with the bay."""

    @property
    def bay(self) -> dict[str, Any]:
        """The area with the bay."""
        area: dict[str, Any] = self.factory["areas"]["bay"]
        return area


@pytest.fixture
def files(tmp_path: Path) -> Files:
    return Files(tmp_path, "bay")


def test_the_bay_has_15_places_that_point_away_from_the_arm(files: Files) -> None:
    assert files.start() == 0

    run = files.run()
    [arm] = [arm for arm in run.arms if arm.area == "bay"]
    places = [place for place in run.places if place.type == "bay"]
    assert (arm.vendor, arm.model, arm.plugin) == ("Grumholt", "300", "grumholt")
    assert len({place.name for place in places}) == 15
    assert {place.area for place in places} == {"bay"}
    for place in places:
        away = (place.x - arm.x) * math.cos(place.turn) + (place.y - arm.y) * math.sin(place.turn)
        assert away > 0.5


def test_the_parts_start_in_the_bay_and_can_end_there_or_in_the_rack(files: Files) -> None:
    assert files.start() == 0

    assert [(part.name, part.start, part.end_type) for part in files.run().parts] == [
        ("finished-plate-1", "bay-left-1", "bay"),
        ("checked-block-1", "bay-left-2", "storage"),
    ]


def _with_waiting_plates(files: Files, count: int = 1) -> None:
    """Replace the orders: the plates start at waiting places and go to the bay."""
    files.scenario["stock"] = {"plate": {"count": count, "place": "waiting"}}
    files.scenario["orders"] = [{"product": "finished-plate", "quantity": count}]


def test_a_part_that_starts_at_a_waiting_place_does_not_start_in_the_bay(files: Files) -> None:
    _with_waiting_plates(files)

    assert files.start() == 0

    [part] = files.run().parts
    # An order without a destination leaves the factory.
    assert (part.start, part.end_type) == ("rack-1", "bay")


def _without_bay(files: Files) -> None:
    files.bay["places"] = []


def _without_bay_at_the_end(files: Files) -> None:
    _without_bay(files)
    _with_waiting_plates(files)


def _with_a_weak_arm(files: Files) -> None:
    files.bay["arm"]["accepts"]["max_mass"] = 0.3
    _with_waiting_plates(files)


def _with_too_few_places_at_the_end(files: Files) -> None:
    files.bay["places"] = [{"name": "bay-back", "type": "bay", "count": 2, "position": [0.0, 0.6]}]
    _with_waiting_plates(files, 3)


@pytest.mark.parametrize(
    ("change", "problem"),
    [
        (_without_bay, "bay.yaml, $.stock: 2 pieces need bay places, but the factory has only 0."),
        (_without_bay_at_the_end, "The factory has no bay for the part type finished-plate."),
        (
            _with_a_weak_arm,
            (
                "No arm in the area bay accepts the part type finished-plate "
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
