from pathlib import Path

from estafet_common.run_file import Cell, RunFile, RunFileError, Step, parse_run_file, read_run_file

EXAMPLE = Path(__file__).parents[3] / "api/run-file/example.json"


def test_the_example_of_the_definition_can_be_read() -> None:
    run = read_run_file(EXAMPLE)

    assert isinstance(run, RunFile)
    assert [place.name for place in run.places] == ["waiting-1", "waiting-2", "inspection-1"]
    assert run.parts[0].name == "B1"
    assert run.parts[0].steps == (Step("inspection", 1),)


def test_a_storage_robot_has_its_cells_and_its_transfer_places() -> None:
    run = read_run_file(EXAMPLE.with_name("example-with-storage.json"))

    assert isinstance(run, RunFile)
    [robot] = run.storage_robots
    assert (robot.vendor, robot.model) == ("Stavrack", "H20")
    assert (robot.incoming, robot.outgoing) == ("storage-in", "storage-out")
    assert robot.cells[-1] == Cell("storage-2-3", 2, 3)
    assert {place.name: place.type for place in run.places}["storage-2-3"] == "storage"
    assert run.parts[0].end_type == "storage"


def test_a_written_file_is_the_same_after_it_is_read_again() -> None:
    run = read_run_file(EXAMPLE)
    assert isinstance(run, RunFile)

    assert parse_run_file(run.to_json()) == run


def test_a_wrong_value_gives_an_error_with_its_position() -> None:
    text = EXAMPLE.read_text(encoding="utf-8").replace('"mass": 0.6', '"mass": "heavy"')

    error = parse_run_file(text)

    assert isinstance(error, RunFileError)
    assert "parts[0].mass" in error.reason


def test_a_missing_file_gives_an_error(tmp_path: Path) -> None:
    error = read_run_file(tmp_path / "run.json")

    assert isinstance(error, RunFileError)
    assert "run.json" in error.reason
