"""The locks that hold the parts in the 3D world.

The launcher writes one lock into the 3D world for each object that can hold parts and each part.
The world program closes and opens them.
"""

from dataclasses import dataclass

from estafet_common.run_file import RunFile


@dataclass(frozen=True, slots=True)
class LockTopics:
    """Where a lock gets its commands, and where it tells its state."""

    close: str
    open: str
    state: str


# What a lock says when it closed. It says something different when it opened.
CLOSED = "attached"


def lock_topics(holder: str, part: str) -> LockTopics:
    """Return the topics of the lock between an object and a part."""
    lock = f"/locks/{holder}/{part}"
    return LockTopics(f"{lock}/close", f"{lock}/open", f"{lock}/state")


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


def holders(run: RunFile) -> frozenset[str]:
    """Return all objects that can hold a part. Each of them has a lock for each part."""
    return frozenset(
        (
            *(arm.name for arm in run.arms),
            *(robot.name for robot in run.storage_robots),
            *(vehicle.name for vehicle in run.vehicles),
            *holders_of_places(run).values(),
        )
    )
