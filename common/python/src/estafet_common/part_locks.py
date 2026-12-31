"""The objects that can hold parts in the 3D world.

The launcher writes these objects into the 3D world. The world program locks each part to the object
that holds it.
"""

from estafet_common.run_file import RunFile


def row_name(place: str) -> str:
    """Return the name of the rack below a place. The name of the place has also a number."""
    return place.rsplit("-", 1)[0]


def storage_rack_name(robot: str) -> str:
    """Return the name of the rack around a storage robot."""
    return f"{robot}-rack"


def holders_of_places(run: RunFile) -> dict[str, str]:
    """Return the object below each place. A dock has none, because the vehicle there can leave."""
    storage = {
        place: storage_rack_name(robot.name)
        for robot in run.storage_robots
        for place in robot.places
    }
    machines = {machine.name: machine.name for machine in run.machines}
    return {
        place.name: (storage | machines).get(place.name, row_name(place.name))
        for place in run.places
        if place.type != "dock"
    }


def holder_links(run: RunFile) -> dict[str, str]:
    """Return all objects that can hold a part, each with the link that the part is locked to."""
    return {
        **{arm.name: "palm" for arm in run.arms},
        **{robot.name: "fork" for robot in run.storage_robots},
        **{vehicle.name: "body" for vehicle in run.vehicles},
        **dict.fromkeys(holders_of_places(run).values(), "body"),
    }
