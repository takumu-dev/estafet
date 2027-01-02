"""Makes all objects of a factory from its file, with their positions on the floor."""

import math
from collections.abc import Mapping
from dataclasses import dataclass

from estafet_common.run_file import Arm, Machine, Place, StorageRobot
from estafet_common.vehicle_shape import TRAY_HEIGHT

from estafet_launcher.footprints import Footprint, footprints
from estafet_launcher.input_files import (
    AreaEntry,
    ArmEntry,
    DeviceEntry,
    Factory,
    MachineEntry,
    MaterialEntry,
    PlacesEntry,
    StorageEntry,
)
from estafet_launcher.storage_rack import (
    cells_of,
    lane_center,
    rack_refusal,
    storage_places,
    transfer_names,
    turn_of,
)

# The height of all surfaces where parts stand.
SURFACE_HEIGHT = 0.45
# The distance between the centers of two places in a row. The open fingers need this space.
PLACE_DISTANCE = 0.15


type PartTypes = Mapping[str, MaterialEntry]
"""The part types that a device can accept or refuse, by name."""


@dataclass(frozen=True, slots=True)
class Equipment:
    """All objects of a factory that do not move."""

    arms: tuple[Arm, ...]
    machines: tuple[Machine, ...]
    storage_robots: tuple[StorageRobot, ...]
    places: tuple[Place, ...]
    # The area of each object on the floor. A place is a part of a larger object, or it is a dock.
    footprints: tuple[Footprint, ...]


def dock_name(area: str, dock: str) -> str:
    """Return the name of a dock in the run file. Two areas can use the same name for a dock."""
    return f"{area}-{dock}"


def _row(area: str, row: PlacesEntry) -> list[Place]:
    turn = math.radians(row.turn)
    places = []
    for index in range(row.count):
        offset = (index - (row.count - 1) / 2) * PLACE_DISTANCE
        places.append(
            Place(
                name=f"{row.name}-{index + 1}",
                area=area,
                type=row.type,
                x=row.position[0] + offset * math.cos(turn),
                y=row.position[1] + offset * math.sin(turn),
                z=SURFACE_HEIGHT,
                # A part points from the front side to the back side.
                turn=turn + math.pi / 2,
            )
        )
    return places


def _places(name: str, area: AreaEntry) -> list[Place]:
    places = [place for row in area.places for place in _row(name, row)]
    places += [
        Place(
            name=machine.name,
            area=name,
            type="machine",
            x=machine.position[0],
            y=machine.position[1],
            z=SURFACE_HEIGHT,
            turn=math.radians(machine.turn) + math.pi / 2,
        )
        for machine in area.machines
    ]
    places += [
        Place(
            name=dock_name(name, dock.name),
            area=name,
            type="dock",
            x=dock.position[0],
            y=dock.position[1],
            z=TRAY_HEIGHT,
            # The vehicle looks from the front side to the back side.
            turn=math.radians(dock.turn) + math.pi / 2,
        )
        for dock in area.docks
    ]
    if area.storage is not None:
        places += storage_places(name, area.storage)
    return places


def _accepted_types(entry: DeviceEntry, types: PartTypes) -> tuple[str, ...]:
    return tuple(name for name, piece in types.items() if entry.accepts.refusal(piece) is None)


def _arm(area: str, entry: ArmEntry, types: PartTypes) -> Arm:
    return Arm(
        name=entry.name,
        area=area,
        plugin=entry.plugin,
        vendor=entry.vendor,
        model=entry.model,
        address=entry.address,
        settings=entry.settings,
        accepted_types=_accepted_types(entry, types),
        x=entry.position[0],
        y=entry.position[1],
    )


def _machine(area: str, entry: MachineEntry, types: PartTypes) -> Machine:
    return Machine(
        name=entry.name,
        area=area,
        plugin=entry.plugin,
        vendor=entry.vendor,
        model=entry.model,
        address=entry.address,
        settings=entry.settings,
        accepted_types=_accepted_types(entry, types),
        type=entry.type,
    )


def _storage_robot(
    area: str, storage: StorageEntry, planned_move: float, types: PartTypes
) -> StorageRobot:
    entry = storage.robot
    x, y = lane_center(storage)
    incoming, outgoing = transfer_names(storage)
    return StorageRobot(
        name=entry.name,
        area=area,
        plugin=entry.plugin,
        vendor=entry.vendor,
        model=entry.model,
        address=entry.address,
        settings=entry.settings,
        accepted_types=tuple(
            name for name in _accepted_types(entry, types) if rack_refusal(types[name]) is None
        ),
        x=x,
        y=y,
        turn=turn_of(storage),
        incoming=incoming,
        outgoing=outgoing,
        cells=cells_of(storage),
        planned_move=planned_move,
    )


def equipment_of(factory: Factory, types: PartTypes) -> Equipment:
    """Return the objects of a factory. Each device knows which of the part types it accepts."""
    areas = factory.areas.items()
    places = tuple(place for name, area in areas for place in _places(name, area))
    arms = tuple(_arm(name, area.arm, types) for name, area in areas)
    machines = tuple(
        _machine(name, machine, types) for name, area in areas for machine in area.machines
    )
    # Without this time, no run starts: the check of the factory finds it.
    planned_move = factory.planned_times.storage_move or 0.0
    robots = tuple(
        _storage_robot(name, area.storage, planned_move, types)
        for name, area in areas
        if area.storage is not None
    )
    objects = footprints(arms, machines, robots, places)
    return Equipment(arms, machines, robots, places, tuple(objects))
