"""The places for the parts that are not good, and the scenarios that need them."""

import math
from collections import Counter
from pathlib import Path

import pytest
from estafet_common.arm_kinematics import reaches
from estafet_launcher.testing import FactoryFiles


@pytest.fixture
def files(tmp_path: Path) -> FactoryFiles:
    return FactoryFiles(tmp_path, "one-part")


def test_the_factory_has_6_reject_places_beside_the_arm_of_the_inspection(
    files: FactoryFiles,
) -> None:
    assert files.start() == 0

    run = files.run()
    [arm] = [arm for arm in run.arms if arm.area == "inspection"]
    places = [place for place in run.places if place.type == "reject"]
    assert Counter(place.area for place in places) == {"inspection": 6}
    for place in places:
        assert reaches(place.x - arm.x, place.y - arm.y, place.z)
        # Nearer to its base, the arm has no space to fold.
        assert math.dist((place.x, place.y), (arm.x, arm.y)) > 0.35


def test_no_part_starts_at_a_reject_place(files: FactoryFiles) -> None:
    files.factory["areas"]["inspection"]["places"].reverse()

    assert files.start() == 0

    assert [part.start for part in files.run().parts] == ["waiting-1"]


def test_neither_the_stock_nor_an_order_can_have_a_reject_place(
    files: FactoryFiles, capsys: pytest.CaptureFixture[str]
) -> None:
    files.scenario["stock"]["block"]["place"] = "reject"
    files.scenario["orders"][0]["destination"] = "reject"

    assert files.start() == 1

    errors = capsys.readouterr().err
    assert "$.stock.block.place: 'reject' is not one of" in errors
    assert "$.orders[0].destination: 'reject' is not one of" in errors
