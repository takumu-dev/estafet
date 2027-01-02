"""The products files: what a factory can make, and how."""

from collections.abc import Callable
from pathlib import Path
from typing import Any

import pytest
from estafet_launcher.input_files import Products
from estafet_launcher.product_folder import ProductFolder
from estafet_launcher.testing import FactoryFiles

ROOT = Path(__file__).parents[2]


@pytest.fixture
def files(tmp_path: Path) -> FactoryFiles:
    return FactoryFiles(tmp_path, "full-run")


@pytest.mark.parametrize("name", [path.stem for path in sorted((ROOT / "products").glob("*.yaml"))])
def test_each_products_file_is_correct(name: str) -> None:
    products = ProductFolder(ROOT).read(name)

    assert isinstance(products, Products)
    assert products.name == name


def _with_an_unknown_material(products: dict[str, Any]) -> None:
    products["parts"]["feet"]["from"] = "plat"


def _with_an_unknown_part(products: dict[str, Any]) -> None:
    products["products"]["toy-robot"]["parts"]["arm"] = 2


def _with_an_unknown_program(products: dict[str, Any]) -> None:
    products["parts"]["head"]["steps"][1] = "wash/9"


def _with_an_unknown_machine_type(products: dict[str, Any]) -> None:
    products["parts"]["head"]["steps"][1] = "oven/1"


def _with_the_name_of_a_part(products: dict[str, Any]) -> None:
    products["products"]["head"] = {"parts": {"body": 1}}


def _with_a_short_maximum(products: dict[str, Any]) -> None:
    products["time_limits"][0]["maximum"] = 479.5


def _with_a_limit_for_an_unknown_machine_type(products: dict[str, Any]) -> None:
    products["time_limits"][0]["before"] = "oven"


def _with_two_limits_for_the_same_types(products: dict[str, Any]) -> None:
    products["time_limits"].append({"after": "cnc", "before": "wash", "planned": 1, "maximum": 2})


def _with_an_unknown_field(products: dict[str, Any]) -> None:
    products["parts"]["feet"]["size"] = 7


@pytest.mark.parametrize(
    ("change", "problem"),
    [
        (_with_an_unknown_material, "$.parts.feet.from: There is no material plat."),
        (_with_an_unknown_part, "$.products.toy-robot.parts.arm: There is no part arm."),
        (_with_an_unknown_program, "$.parts.head.steps[1]: There is no program wash/9."),
        (_with_an_unknown_machine_type, "$.parts.head.steps[1]: There is no program oven/1."),
        (
            _with_the_name_of_a_part,
            "$.products.head: There is also a part with the name head.",
        ),
        (
            _with_a_short_maximum,
            "$.time_limits[0].maximum: The maximum of 479.5 s is less than the planned 480 s.",
        ),
        (
            _with_a_limit_for_an_unknown_machine_type,
            "$.time_limits[0].before: There are no programs for the machine type oven.",
        ),
        (
            _with_two_limits_for_the_same_types,
            "$.time_limits[1]: There is already a time limit from cnc to wash.",
        ),
        (
            _with_an_unknown_field,
            "$.parts.feet: Additional properties are not allowed ('size' was unexpected)",
        ),
    ],
)
def test_a_wrong_products_file_stops_the_start_with_the_file_and_the_field(
    files: FactoryFiles,
    capsys: pytest.CaptureFixture[str],
    change: Callable[[dict[str, Any]], None],
    problem: str,
) -> None:
    change(files.products)

    assert files.start() == 1

    assert capsys.readouterr().err.splitlines() == [f"toy-robot.yaml, {problem}"]


def test_the_products_of_the_scenario_replace_those_of_the_factory(files: FactoryFiles) -> None:
    files.scenario |= {
        "products": "short-steps",
        "orders": [{"product": "checked-tube", "quantity": 1}],
        "spare_parts": [],
    }

    assert files.start() == 0

    assert [part.name for part in files.run().parts] == ["checked-tube-1"]


def test_without_a_products_file_there_is_no_run(
    files: FactoryFiles, capsys: pytest.CaptureFixture[str]
) -> None:
    del files.factory["products"]

    assert files.start() == 1

    assert capsys.readouterr().err.splitlines() == [
        "full-run.yaml must have the field products, because the factory file does not have it."
    ]


def test_a_missing_products_file_stops_the_start_with_its_name(
    files: FactoryFiles, capsys: pytest.CaptureFixture[str]
) -> None:
    files.factory["products"] = "nothing"

    assert files.start() == 1

    assert capsys.readouterr().err.startswith("nothing.yaml cannot be read: ")
