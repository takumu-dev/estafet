from dataclasses import replace
from pathlib import Path

from estafet_common.part_locks import holder_links, holders_of_places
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


def test_each_object_that_can_hold_a_part_has_the_link_that_carries_it() -> None:
    with_storage = read_run_file(EXAMPLES / "example-with-storage.json")
    with_vehicles = read_run_file(EXAMPLES / "example-with-vehicles.json")
    assert isinstance(with_storage, RunFile)
    assert isinstance(with_vehicles, RunFile)

    assert holder_links(with_storage) == {
        "arm-2": "palm",
        "storage-robot-1": "fork",
        "storage-robot-1-rack": "body",
        "waiting": "body",
        "inspection-1": "body",
    }
    assert holder_links(with_vehicles) == {
        "arm-1": "palm",
        "arm-2": "palm",
        "vehicle-1": "body",
        "vehicle-2": "body",
        "rack": "body",
        "waiting": "body",
        "cnc-1": "body",
        "inspection-1": "body",
    }
