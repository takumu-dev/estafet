from dataclasses import replace
from pathlib import Path

from estafet_common.part_locks import holders_of_places, lock_topics
from estafet_common.run_file import RunFile, read_run_file

EXAMPLES = Path(__file__).parents[3] / "api/run-file"


def test_each_place_belongs_to_the_object_below_it() -> None:
    with_storage = read_run_file(EXAMPLES / "example-with-storage.json")
    with_vehicles = read_run_file(EXAMPLES / "example-with-vehicles.json")
    assert isinstance(with_storage, RunFile)
    assert isinstance(with_vehicles, RunFile)
    docks = [place for place in with_vehicles.places if place.type == "dock"]
    run = replace(with_storage, places=(*with_storage.places, *docks))

    holders = holders_of_places(run)

    assert holders["waiting-1"] == holders["waiting-2"] == "waiting"
    assert holders["inspection-1"] == "inspection-1"
    assert holders["storage-in"] == holders["storage-1-2"] == "storage-robot-1-rack"
    # The part at a dock stands on a vehicle.
    assert holders.keys().isdisjoint(dock.name for dock in docks)


def test_each_lock_has_its_own_topics() -> None:
    first, second = lock_topics("arm-1", "A1"), lock_topics("arm-1", "A2")

    assert len({first.close, first.open, first.state, second.close, second.open}) == 5
