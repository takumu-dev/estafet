"""The orders and the stock of a scenario become the parts of the run."""

from pathlib import Path
from typing import Any

import pytest
from estafet_common.run_file import Part
from estafet_launcher.testing import FactoryFiles


@pytest.fixture
def files(tmp_path: Path) -> FactoryFiles:
    files = FactoryFiles(tmp_path, "full-run")
    files.scenario["stock"] = {"plate": 4, "block": 4, "tube": 4}
    files.scenario["orders"] = [{"product": "toy-robot", "quantity": 1}]
    del files.scenario["spare_parts"]
    return files


def _parts(files: FactoryFiles) -> dict[str, Part]:
    assert files.start() == 0
    return {part.name: part for part in files.run().parts}


def test_a_product_becomes_all_its_parts(files: FactoryFiles) -> None:
    files.products["products"]["toy-robot"]["parts"] = {"head": 1, "feet": 2, "body": 1}

    parts = _parts(files)

    # The sequence is the one of the parts in the products file.
    assert list(parts) == ["feet-1", "feet-2", "body-1", "head-1"]
    body = parts["body-1"]
    assert (body.type, body.shape, body.material, body.mass) == ("body", "block", "steel", 0.6)
    assert (body.length, body.width, body.height) == (0.05, 0.05, 0.08)
    assert [(step.machine_type, step.program) for step in body.steps] == [
        ("cnc", 2),
        ("wash", 2),
        ("cnc", 3),
        ("wash", 3),
        ("inspection", 2),
    ]


def test_people_can_also_order_a_part(files: FactoryFiles) -> None:
    files.scenario["orders"] = [{"product": "head", "quantity": 2}]

    assert list(_parts(files)) == ["head-1", "head-2"]


def test_the_numbers_of_a_type_go_on_in_the_next_order(files: FactoryFiles) -> None:
    files.scenario["orders"] = [
        {"product": "feet", "quantity": 2, "destination": "storage"},
        {"product": "toy-robot", "quantity": 1},
        {"product": "feet", "quantity": 1, "destination": "waiting", "time": 12.5},
    ]

    feet = [part for part in _parts(files).values() if part.type == "feet"]

    assert [(part.name, part.end_type, part.arrival) for part in feet] == [
        ("feet-1", "storage", None),
        ("feet-2", "storage", None),
        ("feet-3", "bay", None),
        ("feet-4", "waiting", 12.5),
    ]


def test_a_number_alone_is_for_pieces_in_the_storage_rack(files: FactoryFiles) -> None:
    files.scenario["stock"]["tube"] = {"count": 1, "place": "bay"}

    parts = _parts(files)

    assert {name: part.start for name, part in parts.items()} == {
        "feet-1": "storage-1-1",
        "body-1": "storage-1-2",
        "head-1": "bay-left-1",
    }


def test_the_run_does_not_have_the_pieces_that_no_order_uses(files: FactoryFiles) -> None:
    files.scenario["orders"] = [{"product": "feet", "quantity": 1}]

    assert list(_parts(files)) == ["feet-1"]


def test_the_spare_parts_have_the_next_numbers_and_come_last(files: FactoryFiles) -> None:
    files.scenario["spare_parts"] = [
        {"product": "toy-robot", "quantity": 1, "destination": "storage"}
    ]

    parts = _parts(files).values()

    assert [(part.name, part.is_spare, part.end_type) for part in parts] == [
        ("feet-1", False, "bay"),
        ("body-1", False, "bay"),
        ("head-1", False, "bay"),
        ("feet-2", True, "storage"),
        ("body-2", True, "storage"),
        ("head-2", True, "storage"),
    ]
    assert all(part.arrival is None for part in parts)


def test_the_spare_parts_do_not_change_the_places_of_the_other_parts(files: FactoryFiles) -> None:
    before = {name: part.start for name, part in _parts(files).items()}
    files.scenario["spare_parts"] = [{"product": "toy-robot", "quantity": 1}]

    after = {name: part.start for name, part in _parts(files).items()}

    assert before.items() <= after.items()
    assert len(set(after.values())) == 6


def test_a_type_can_have_only_spare_parts(files: FactoryFiles) -> None:
    files.scenario["orders"] = [{"product": "feet", "quantity": 1}]
    files.scenario["spare_parts"] = [{"product": "head", "quantity": 1}]

    parts = _parts(files).values()

    assert {part.name: part.is_spare for part in parts} == {"feet-1": False, "head-1": True}


_SPARE_FEET = {"product": "feet", "quantity": 1}


@pytest.mark.parametrize(
    ("changes", "problem"),
    [
        (
            {"orders": [{"product": "car", "quantity": 1}]},
            "$.orders[0].product: The file toy-robot.yaml has no product car.",
        ),
        (
            {"spare_parts": [{"product": "plate", "quantity": 1}]},
            "$.spare_parts[0].product: The file toy-robot.yaml has no product plate.",
        ),
        (
            {"stock": {"plate": 1, "block": 1, "tube": 1, "wood": 1}},
            "$.stock.wood: The file toy-robot.yaml has no material wood.",
        ),
        (
            {"stock": {"plate": 1, "block": 1}},
            "$.stock.tube: The orders need 1 pieces of tube, but the stock has 0.",
        ),
        (
            {"spare_parts": [{"product": "head", "quantity": 4}]},
            "$.stock.tube: The orders need 5 pieces of tube, but the stock has 4.",
        ),
        (
            {"stock": {"plate": 7, "block": 7, "tube": 7}},
            "$.stock: 21 pieces need storage places, but the factory has only 20.",
        ),
        (
            {"orders": [{"product": "feet", "quantity": 1, "time": 5}]},
            "$.orders: No order is there at the start.",
        ),
        (
            {"orders": [{"product": "feet", "quantity": 1, "time": 0}]},
            "$.orders[0].time: 0 is less than or equal to the minimum of 0",
        ),
        (
            {"orders": [{"product": "feet", "quantity": 0}]},
            "$.orders[0].quantity: 0 is less than the minimum of 1",
        ),
        (
            {"orders": [{"product": "feet"}]},
            "$.orders[0]: 'quantity' is a required property",
        ),
        (
            {"spare_parts": [_SPARE_FEET, _SPARE_FEET | {"destination": "storage"}]},
            (
                "$.spare_parts[1].destination: The spare parts of the type feet must all have the "
                "same destination, because one button adds them."
            ),
        ),
        ({"orders": []}, "$.orders: [] should be non-empty"),
        ({"stock": {"plate": 1e30}}, "$.stock.plate: 1e+30 is greater than the maximum of 1000"),
        ({"stock": {"plate": -1}}, "$.stock.plate: -1 is less than the minimum of 0"),
        ({"stock": {"plate": {"count": 1}}}, "$.stock.plate: 'place' is a required property"),
    ],
)
def test_orders_that_do_not_fit_stop_the_start_with_the_field(
    files: FactoryFiles,
    capsys: pytest.CaptureFixture[str],
    changes: dict[str, Any],
    problem: str,
) -> None:
    files.scenario |= changes

    assert files.start() == 1

    assert f"full-run.yaml, {problem}" in capsys.readouterr().err.splitlines()


_ORDER = {"product": "feet", "quantity": 1}


@pytest.mark.parametrize(
    ("changes", "problem"),
    [
        (
            {"deliveries": [{"time": 60, "materials": {"plate": 2}}]},
            "$.deliveries[0]: Deliveries are not possible yet.",
        ),
        (
            {"orders": [_ORDER, _ORDER | {"urgent": True}]},
            "$.orders[1].urgent: Urgent orders are not possible yet.",
        ),
        (
            {"orders": [_ORDER | {"due": 900}]},
            "$.orders[0].due: A time when an order must be complete is not possible yet.",
        ),
        (
            {"problems": [{"device": "cnc-1", "time": 60, "failed": 30}]},
            "$.problems[0].device: A failure of a full device is not possible yet.",
        ),
    ],
)
def test_what_is_not_possible_yet_stops_the_start_with_one_sentence(
    files: FactoryFiles,
    capsys: pytest.CaptureFixture[str],
    changes: dict[str, Any],
    problem: str,
) -> None:
    files.scenario |= changes

    assert files.start() == 1

    assert capsys.readouterr().err.splitlines() == [f"full-run.yaml, {problem}"]


def test_an_order_can_say_that_it_is_not_urgent(files: FactoryFiles) -> None:
    files.scenario["orders"][0]["urgent"] = False
    files.scenario["deliveries"] = []

    assert files.start() == 0


def test_a_scenario_file_of_version_1_gives_one_sentence_that_explains_the_change(
    files: FactoryFiles, capsys: pytest.CaptureFixture[str]
) -> None:
    files.scenario = {
        "version": 1,
        "name": "full-run",
        "factory": "standard",
        "programs": {"inspection": {1: 20}},
        "routes": {"A": {"start": "waiting", "steps": ["inspection/1"], "end": "waiting"}},
        "parts": {"A": 1},
    }

    assert files.start() == 1

    assert capsys.readouterr().err.splitlines() == [
        (
            "full-run.yaml, $.version: The file has version 1, but in version 2 a scenario has a "
            "stock and orders, and a file in the folder products has the parts with their steps "
            "and process times."
        )
    ]


def test_the_parts_of_an_order_need_places_in_an_area_that_they_can_start_in(
    tmp_path: Path, capsys: pytest.CaptureFixture[str]
) -> None:
    files = FactoryFiles(tmp_path, "one-part")
    files.scenario["stock"]["block"]["count"] = 7
    files.scenario["orders"][0]["quantity"] = 7

    assert files.start() == 1

    assert capsys.readouterr().err.splitlines() == ["The factory has not enough waiting places."]


def test_two_orders_with_the_same_problem_give_one_sentence(
    files: FactoryFiles, capsys: pytest.CaptureFixture[str]
) -> None:
    files.scenario["orders"] = [_ORDER, _ORDER | {"destination": "storage"}]
    del files.factory["areas"]["machining"]["machines"][0]

    assert files.start() == 1

    assert capsys.readouterr().err.splitlines() == [
        "The factory has no cnc machine for the part type feet."
    ]


def test_a_part_cannot_have_the_name_of_an_object(
    files: FactoryFiles, capsys: pytest.CaptureFixture[str]
) -> None:
    files.factory["areas"]["machining"]["machines"][0]["name"] = "feet-1"

    assert files.start() == 1

    assert capsys.readouterr().err.splitlines() == [
        "The factory has an object with the name of the part feet-1."
    ]
