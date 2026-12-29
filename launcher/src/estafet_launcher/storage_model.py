"""How a storage rack and its robot look in the 3D world.

The frame is the one of storage_rack.py.
"""

import math
from collections.abc import Iterable, Iterator
from dataclasses import dataclass

from estafet_common.part_locks import storage_rack_name
from estafet_common.run_file import StorageRobot
from estafet_common.storage_axes import AXIS_NAMES, STAGE_JOINT, START_POSITIONS

from estafet_launcher.detailed_models import DetailedModel
from estafet_launcher.part_locks import PartLocks
from estafet_launcher.shapes import (
    DARK,
    GRAY,
    TABLE_FRICTION,
    Shapes,
    Size,
    box,
    fixed_model,
    inertia,
    solid,
    system,
    together,
    visual,
)
from estafet_launcher.storage_rack import (
    CELL_DEPTH,
    COLUMN_DISTANCE,
    FIRST_ROW_HEIGHT,
    FORK_WIDTH,
    GAP_WIDTH,
    LANE_MARGIN,
    REACH,
    ROW_DISTANCE,
    TABLE_DEPTH,
    TABLE_LENGTH,
    TRANSFER_HEIGHT,
    TRANSFER_OFFSET,
    column_offset,
    lane_length,
    row_height,
    size_of,
)

_RED = "0.74 0.12 0.16"
_LIGHT = "0.84 0.85 0.86"
_POST = 0.02
_SUPPORT_HEIGHT = 0.012
# The beams carry the supports. They are below the way of the fork.
_BEAM: tuple[float, float] = (0.012, 0.02)
_BEAM_TOP = -0.03
# How deep the gaps in the table are, so that the fork can go in below the parts.
_CHANNEL_DEPTH = 0.05
_RAIL_HEIGHT = 0.03
_TOP_RAIL_WIDTH = 0.05
# The space between the mast and the rail above it.
_TOP_GAP = 0.01
_TIE_HEIGHT = 0.02
_SIGN: Size = (0.012, 0.36, 0.07)
# The mast stands beside the parts on the fork.
_MAST_Y = 0.105
_MAST: tuple[float, float] = (0.05, 0.04)
_CHASSIS_TOP = 0.14
# The lowest piece of the mast ends here. Then there is one more piece for each row.
_MAST_FOOT_TOP = 0.32
_FORK_HEIGHT = 0.008
_STAGE_HEIGHT = 0.006
_CARRIAGE_HEIGHT = 0.02
# How far an axis can go farther than its farthest place.
_AXIS_MARGIN = 0.03
# How fast a joint follows its target, in radians per second. See the joints of the arms.
_DRIVE_FREQUENCY = 40.0


@dataclass(frozen=True, slots=True)
class _Axis:
    """A joint that a motor pushes. A joint and a link must not have the same name."""

    name: str
    parent: str
    child: str
    direction: str
    limits: tuple[float, float]
    # The most force of the motor, in newtons. At full speed, most of it works against the damping.
    effort: float
    # How much mass the motor moves, in kilograms. It sets the stiffness.
    load: float


def _mast_top(rows: int) -> float:
    return _MAST_FOOT_TOP + rows * ROW_DISTANCE


def _piece(name: str, position: Size, shapes: Shapes, turn: float = 0.0) -> str:
    """Return a link of the rack. It does not move."""
    x, y, z = position
    return f"<link name='{name}'><pose>{x:g} {y:g} {z:g} 0 0 {turn:g}</pose>{shapes}</link>"


def _top_rail_height(rows: int) -> float:
    return _mast_top(rows) + _TOP_GAP


def _supports() -> Shapes:
    """Return the two supports of a cell and their beams. The parts stand at the origin."""
    width = (COLUMN_DISTANCE - _POST - GAP_WIDTH) / 2
    y = (GAP_WIDTH + width) / 2
    return together(
        solid(
            f"{side}_support",
            box((CELL_DEPTH, width, _SUPPORT_HEIGHT)),
            _LIGHT,
            f"0 {sign * y:g} {-_SUPPORT_HEIGHT / 2:g} 0 0 0",
            TABLE_FRICTION,
        )
        for side, sign in (("left", 1), ("right", -1))
    ) + together(
        solid(
            f"{side}_beam",
            box((_BEAM[0], COLUMN_DISTANCE - _POST, _BEAM[1])),
            _RED,
            f"{sign * (CELL_DEPTH - _BEAM[0]) / 2:g} 0 {_BEAM_TOP - _BEAM[1] / 2:g} 0 0 0",
        )
        for side, sign in (("front", -1), ("back", 1))
    )


def _posts(name: str, bottom: float, top: float, y: float = 0.0) -> Shapes:
    """Return the front post and the back post between two columns."""
    x = (CELL_DEPTH - _POST) / 2
    return together(
        solid(
            f"{side}_{name}",
            box((_POST, _POST, top - bottom)),
            GRAY,
            f"{sign * x:g} {y:g} {(bottom + top) / 2:g} 0 0 0",
        )
        for side, sign in (("front", -1), ("back", 1))
    )


def _cells(rows: int, columns: int, detailed: DetailedModel) -> Iterator[str]:
    # The posts of a row go from its supports to the supports of the next row.
    low, high = -_SUPPORT_HEIGHT, ROW_DISTANCE - _SUPPORT_HEIGHT
    side = COLUMN_DISTANCE / 2
    cell = detailed.look("cell", _supports() + _posts("post", low, high, side))
    end = detailed.look("end", _posts("post", low, high))
    foot = detailed.look("foot", _posts("foot", 0, FIRST_ROW_HEIGHT + low))
    for row in range(1, rows + 1):
        z = row_height(row)
        for column in range(1, columns + 1):
            yield _piece(f"cell_{row}_{column}", (REACH, column_offset(column, columns), z), cell)
        yield _piece(f"end_{row}", (REACH, column_offset(columns + 0.5, columns), z), end)
    for number in range(columns + 1):
        yield _piece(f"foot_{number}", (REACH, column_offset(number + 0.5, columns), 0), foot)


def _top(rows: int, columns: int, detailed: DetailedModel) -> Iterator[str]:
    """Return what holds the upper rail: a tie above each row of posts. A sign stands on them."""
    bottom = row_height(rows + 1) - _SUPPORT_HEIGHT
    top = _top_rail_height(rows) + _RAIL_HEIGHT
    back = REACH + CELL_DEPTH / 2
    front = -_TOP_RAIL_WIDTH / 2
    tie = detailed.look(
        "tie",
        _posts("stub", bottom - top, 0)
        + solid(
            "tie",
            box((back - front, _POST, _TIE_HEIGHT)),
            GRAY,
            f"{(front + back) / 2 - REACH:g} 0 {_TIE_HEIGHT / 2:g} 0 0 0",
        ),
    )
    for number in range(columns + 1):
        yield _piece(f"tie_{number}", (REACH, column_offset(number + 0.5, columns), top), tie)
    sign = detailed.look("sign", solid("sign", box(_SIGN), _RED, f"0 0 {_SIGN[2] / 2:g} 0 0 0"))
    yield _piece("sign", (0, 0, top + _TIE_HEIGHT), sign)


def _rails(rows: int, columns: int, detailed: DetailedModel) -> Iterator[str]:
    """Return the rail on the floor and the one above the mast."""
    length, end = lane_length(columns), LANE_MARGIN
    middle = length - 2 * end
    count = round(middle / COLUMN_DISTANCE)
    width = middle / count
    for name, x_size, height, z in (
        ("floor_rail", 0.04, _RAIL_HEIGHT, 0.0),
        ("top_rail", _TOP_RAIL_WIDTH, _RAIL_HEIGHT, _top_rail_height(rows)),
    ):
        pose = f"0 0 {height / 2:g} 0 0 0"
        piece = detailed.look(name, solid(name, box((x_size, width, height)), GRAY, pose))
        last = solid(name, box((x_size, end, height)), GRAY, pose)
        if name == "floor_rail":
            # A stop for the case that the drive has a problem.
            last += solid(
                "stop", box((0.06, 0.03, 0.07)), _RED, f"0 {0.015 - end / 2:g} 0.065 0 0 0"
            )
        stop = detailed.look(f"{name}_end", last)
        for number in range(count):
            yield _piece(f"{name}_{number}", (0, (number + 0.5) * width - middle / 2, z), piece)
        yield _piece(f"{name}_right", (0, -(length - end) / 2, z), stop)
        yield _piece(f"{name}_left", (0, (length - end) / 2, z), stop, math.pi)


def _table() -> Shapes:
    """Return the table with the two transfer places. The fork comes through the gaps."""
    body_top = TRANSFER_HEIGHT - _CHANNEL_DEPTH
    edge, gap = TABLE_LENGTH / 2, GAP_WIDTH / 2
    blocks = (
        ("left", TRANSFER_OFFSET + gap, edge),
        ("middle", gap - TRANSFER_OFFSET, TRANSFER_OFFSET - gap),
        ("right", -edge, -TRANSFER_OFFSET - gap),
    )
    return solid(
        "table",
        box((TABLE_DEPTH, TABLE_LENGTH, body_top)),
        GRAY,
        f"0 0 {body_top / 2:g} 0 0 0",
    ) + together(
        solid(
            f"{name}_top",
            box((TABLE_DEPTH, high - low, _CHANNEL_DEPTH)),
            _LIGHT,
            f"0 {(low + high) / 2:g} {body_top + _CHANNEL_DEPTH / 2:g} 0 0 0",
            TABLE_FRICTION,
        )
        for name, low, high in blocks
    )


def _chassis(rows: int, detailed: DetailedModel) -> Shapes:
    """Return the vehicle on the floor rail with its mast. The origin is on the floor."""
    body = _CHASSIS_TOP - _RAIL_HEIGHT - 0.005
    simple = solid(
        "chassis",
        box((0.14, 0.24, body)),
        _RED,
        f"0 0.05 {_CHASSIS_TOP - body / 2:g} 0 0 0",
    ) + _mast_piece("foot", _CHASSIS_TOP, _MAST_FOOT_TOP)
    shapes = detailed.look("chassis", simple)
    for row in range(rows):
        bottom = _MAST_FOOT_TOP + row * ROW_DISTANCE
        shapes += detailed.look(
            "mast",
            _mast_piece(f"mast_{row}", bottom, bottom + ROW_DISTANCE),
            origin=f"0 0 {bottom:g} 0 0 0",
            name=f"mast_{row}",
        )
    return shapes + detailed.look(
        "head", _head(_mast_top(rows)), origin=f"0 0 {_mast_top(rows):g} 0 0 0"
    )


def _head(top: float) -> Shapes:
    """Return the guides beside the upper rail."""
    return together(
        solid(
            f"{side}_guide",
            box((0.01, 0.04, 0.05)),
            _RED,
            f"{sign * (_TOP_RAIL_WIDTH / 2 + 0.012):g} {_MAST_Y:g} {top + 0.01:g} 0 0 0",
        )
        for side, sign in (("front", -1), ("back", 1))
    )


def _mast_piece(name: str, bottom: float, top: float) -> Shapes:
    pose = f"0 {_MAST_Y:g} {(bottom + top) / 2:g} 0 0 0"
    return solid(name, box((*_MAST, top - bottom)), GRAY, pose)


def _carriage() -> Shapes:
    """Return what goes up and down on the mast. The origin is the upper side of the fork."""
    z = -_FORK_HEIGHT - _STAGE_HEIGHT - _CARRIAGE_HEIGHT / 2
    return (
        solid("plate", box((0.14, 0.06, _CARRIAGE_HEIGHT)), DARK, f"0 0 {z:g} 0 0 0")
        + solid("bracket", box((0.08, 0.05, _CARRIAGE_HEIGHT)), DARK, f"0 0.05 {z:g} 0 0 0")
        + solid("sleeve", box((0.08, 0.07, 0.12)), _RED, f"0 {_MAST_Y:g} 0.026 0 0 0")
    )


def _link(name: str, mass: float, size: Size, shapes: Shapes, height: float = 0.0) -> str:
    # The motors of a real robot carry its weight, so the links have no gravity.
    return (
        f"<link name='{name}'><gravity>false</gravity><pose>0 0 {height:g} 0 0 0</pose>"
        f"{inertia(mass, size)}{shapes}</link>"
    )


def _joint(axis: _Axis) -> str:
    damping = 2 * axis.load * _DRIVE_FREQUENCY
    return (
        f"<joint name='{axis.name}' type='prismatic'><parent>{axis.parent}</parent>"
        f"<child>{axis.child}</child><axis><xyz>{axis.direction}</xyz>"
        f"<limit><lower>{axis.limits[0]:g}</lower><upper>{axis.limits[1]:g}</upper>"
        f"<effort>{axis.effort:g}</effort></limit>"
        f"<dynamics><damping>{damping:g}</damping></dynamics></axis></joint>"
    )


def _motor(robot: str, axis: _Axis) -> str:
    return system(
        "joint-position-controller",
        "JointPositionController",
        f"<joint_name>{axis.name}</joint_name><topic>/{robot}/{axis.name}</topic>"
        f"<initial_position>0</initial_position>"
        f"<p_gain>{axis.load * _DRIVE_FREQUENCY**2:g}</p_gain><i_gain>0</i_gain><d_gain>0</d_gain>"
        f"<cmd_max>{axis.effort:g}</cmd_max><cmd_min>{-axis.effort:g}</cmd_min>",
    )


def _axes(rows: int, columns: int) -> Iterable[_Axis]:
    along, height, reach = AXIS_NAMES
    side = max(column_offset(1, columns), TRANSFER_OFFSET) + _AXIS_MARGIN
    low = FIRST_ROW_HEIGHT - _AXIS_MARGIN - START_POSITIONS.height
    high = max(row_height(rows), TRANSFER_HEIGHT) + _AXIS_MARGIN - START_POSITIONS.height
    stroke = REACH + 0.01
    return (
        # Seen from the transfer places, the robot goes to the right, and y goes to the left.
        _Axis(along, "world", "chassis", "0 -1 0", (-side, side), 1500, 19),
        _Axis(height, "chassis", "carriage", "0 0 1", (low, high), 500, 7),
        _Axis(reach, "carriage", "fork", "1 0 0", (-stroke, stroke), 200, 2.5),
        _Axis(STAGE_JOINT, "carriage", "middle", "1 0 0", (-stroke / 2, stroke / 2), 20, 0.3),
    )


def storage_model(robot: StorageRobot, locks: PartLocks, detailed: DetailedModel) -> str:
    """Return a storage rack with its transfer places, and the robot in its lane."""
    rows, columns = size_of(robot)
    pose = f"{robot.x:g} {robot.y:g} 0 0 0 {robot.turn:g}"
    table = _piece("transfer", (-REACH, 0, 0), detailed.look("transfer", _table()))
    rack = fixed_model(
        storage_rack_name(robot.name),
        pose,
        Shapes(),
        table
        + "".join(_cells(rows, columns, detailed))
        + "".join(_rails(rows, columns, detailed))
        + "".join(_top(rows, columns, detailed))
        + locks.of(storage_rack_name(robot.name)),
    )
    axes = tuple(_axes(rows, columns))
    height = START_POSITIONS.height
    fork_size = (CELL_DEPTH, FORK_WIDTH, _FORK_HEIGHT)
    fork = solid("tongue", box(fork_size), _LIGHT, f"0 0 {-_FORK_HEIGHT / 2:g} 0 0 0", 1.0)
    stage_size = (CELL_DEPTH, FORK_WIDTH - 0.004, _STAGE_HEIGHT)
    stage = visual(
        "stage", box(stage_size), DARK, f"0 0 {-_FORK_HEIGHT - _STAGE_HEIGHT / 2:g} 0 0 0"
    )
    return (
        rack
        # A fixed model has no joints, so the robot is a second model.
        + f"<model name='{robot.name}'><pose>{pose}</pose>"
        + _link("chassis", 12, (0.14, 0.24, _mast_top(rows)), _chassis(rows, detailed))
        + _link("carriage", 4, (0.14, 0.2, 0.12), detailed.look("carriage", _carriage()), height)
        + _link("middle", 0.3, stage_size, detailed.look("stage", stage), height)
        + _link("fork", 1.5, fork_size, detailed.look("fork", fork), height)
        + "".join(_joint(axis) + _motor(robot.name, axis) for axis in axes)
        + system(
            "joint-state-publisher",
            "JointStatePublisher",
            f"<topic>/{robot.name}/joint_states</topic>",
        )
        + locks.of(robot.name, "fork")
        + "</model>"
    )
