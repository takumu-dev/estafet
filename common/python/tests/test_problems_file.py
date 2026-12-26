import json
from pathlib import Path

import pytest
from estafet_common.problems_file import (
    Problem,
    ProblemsFile,
    ProblemsFileError,
    read_problems_file,
)
from jsonschema import Draft202012Validator

FOLDER = Path(__file__).parents[3] / "api/problems-file"


def test_the_example_can_be_read() -> None:
    assert read_problems_file(FOLDER / "example.json") == ProblemsFile(
        (
            Problem(part="B1", step=1, extra_seconds=300, rejected=False),
            Problem(part="B1", step=2, extra_seconds=0, rejected=True),
        )
    )


def test_a_written_file_obeys_the_schema() -> None:
    content = ProblemsFile((Problem("C3", 3, 1.5, rejected=True),)).to_json()

    Draft202012Validator(json.loads((FOLDER / "problems.schema.json").read_text())).validate(
        json.loads(content)
    )


@pytest.mark.parametrize("text", ["{}", "no json", '{"problems": [{"part": "B1"}]}'])
def test_a_file_that_is_not_valid_gives_the_reason(tmp_path: Path, text: str) -> None:
    path = tmp_path / "problems.json"
    path.write_text(text)

    assert isinstance(read_problems_file(path), ProblemsFileError)


def test_a_file_that_is_not_there_gives_the_reason(tmp_path: Path) -> None:
    result = read_problems_file(tmp_path / "problems.json")

    assert isinstance(result, ProblemsFileError)
    assert "problems.json" in result.reason
