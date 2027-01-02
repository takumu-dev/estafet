"""The size of a storage rack, and where its places are. The 3D world and the checks use it.

All lengths are in metres. The origin of a rack is on the floor in the middle of the lane, where the
robot drives. x points to the cells and y points to the first column.

The fork is a narrow tongue without fingers. It goes below the part, so each cell and each transfer
place has two supports with a gap between them.
"""

import math

from estafet_common.run_file import Cell, Place, StorageRobot

from estafet_launcher.input_files import MaterialEntry, StorageEntry

# The distance between the centers of two cells.
COLUMN_DISTANCE = 0.16
ROW_DISTANCE = 0.22
# How high the parts stand in the lowest row. The robot needs the space below it.
FIRST_ROW_HEIGHT = 0.30
# The transfer places have the same height as all other surfaces where parts stand.
TRANSFER_HEIGHT = 0.45
# From the middle of the lane to the center of a cell or a transfer place.
REACH = 0.22
# From the middle of the rack to each of the two transfer places. The arm needs the space between
# them for its open fingers.
TRANSFER_OFFSET = 0.16
# How long the supports are, in the direction of the fork.
CELL_DEPTH = 0.14
# The gap between the supports, and the tongue that goes into it.
GAP_WIDTH = 0.034
FORK_WIDTH = 0.024
# The lane is longer than the columns, because the mast stands beside the fork, and the rails have a
# stop at each end.
LANE_MARGIN = 0.18
LANE_DEPTH = 0.30
TABLE_DEPTH = 0.13
TABLE_LENGTH = 2 * TRANSFER_OFFSET + 0.12

# A part must stand on both supports, also when it is not exactly in the middle.
_MIN_PART_WIDTH = GAP_WIDTH + 0.016
_MAX_PART_WIDTH = 0.08
_MAX_PART_LENGTH = 0.13
_MAX_PART_HEIGHT = 0.15


def rack_refusal(piece: MaterialEntry) -> str | None:
    """Return why a part from this material does not fit into a cell, or None if it does."""
    length, width, height = piece.size
    if width < _MIN_PART_WIDTH:
        return f"the width {width:g} m is less than {_MIN_PART_WIDTH:g} m"
    for name, size, limit in (
        ("length", length, _MAX_PART_LENGTH),
        ("width", width, _MAX_PART_WIDTH),
        ("height", height, _MAX_PART_HEIGHT),
    ):
        if size > limit:
            return f"the {name} {size:g} m is more than {limit:g} m"
    return None


def transfer_names(storage: StorageEntry) -> tuple[str, str]:
    """Return the names of the places for incoming and for outgoing parts."""
    return f"{storage.name}-in", f"{storage.name}-out"


def cells_of(storage: StorageEntry) -> tuple[Cell, ...]:
    """Return all cells of a rack, with the lowest row first."""
    return tuple(
        Cell(f"{storage.name}-{row}-{column}", row, column)
        for row in range(1, storage.rows + 1)
        for column in range(1, storage.columns + 1)
    )


def turn_of(storage: StorageEntry) -> float:
    """Return the direction from the transfer places to the cells, in radians."""
    return math.radians(storage.turn) + math.pi / 2


def lane_center(storage: StorageEntry) -> tuple[float, float]:
    """Return where the origin of a rack is. The file has the middle of the transfer places."""
    return _in_factory(storage.position, turn_of(storage), REACH, 0.0)


def column_offset(column: float, columns: int) -> float:
    """Return y of a column. The left column is 1."""
    return ((columns + 1) / 2 - column) * COLUMN_DISTANCE


def row_height(row: int) -> float:
    """Return how high the parts stand in a row."""
    return FIRST_ROW_HEIGHT + (row - 1) * ROW_DISTANCE


def storage_places(area: str, storage: StorageEntry) -> list[Place]:
    """Return the transfer places and the cells of a rack."""
    turn, center = turn_of(storage), lane_center(storage)

    def place(name: str, *, is_cell: bool, y: float, z: float) -> Place:
        position = _in_factory(center, turn, REACH if is_cell else -REACH, y)
        return Place(name, area, "storage" if is_cell else "transfer", *position, z, turn)

    incoming, outgoing = transfer_names(storage)
    return [
        place(incoming, is_cell=False, y=TRANSFER_OFFSET, z=TRANSFER_HEIGHT),
        place(outgoing, is_cell=False, y=-TRANSFER_OFFSET, z=TRANSFER_HEIGHT),
        *(
            place(
                cell.place,
                is_cell=True,
                y=column_offset(cell.column, storage.columns),
                z=row_height(cell.row),
            )
            for cell in cells_of(storage)
        ),
    ]


def size_of(robot: StorageRobot) -> tuple[int, int]:
    """Return the number of rows and columns."""
    return max(cell.row for cell in robot.cells), max(cell.column for cell in robot.cells)


def lane_length(columns: int) -> float:
    """Return the length of the lane. The robot must also come to the transfer places."""
    return max(columns * COLUMN_DISTANCE, TABLE_LENGTH) + 2 * LANE_MARGIN


def _in_factory(
    origin: tuple[float, float], turn: float, x: float, y: float
) -> tuple[float, float]:
    cos, sin = math.cos(turn), math.sin(turn)
    return origin[0] + x * cos - y * sin, origin[1] + x * sin + y * cos
