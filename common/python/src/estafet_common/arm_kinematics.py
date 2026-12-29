"""The shape of the arm model, and the joint positions for a point in its reach.

The arm has five joints: yaw, shoulder, elbow, wrist and roll. The hand always points down. Lengths
are in metres and angles in radians. Points are in the frame of the arm: the origin is on the floor
under the arm.
"""

import math
from dataclasses import dataclass
from enum import Enum

JOINT_NAMES = ("yaw", "shoulder", "elbow", "wrist", "roll")

SHOULDER_HEIGHT = 0.60
UPPER_ARM_LENGTH = 0.45
FOREARM_LENGTH = 0.40
# From the wrist joint to the point between the fingers that holds a part.
TOOL_LENGTH = 0.20
# The point between the fingers is this high above a surface when the fingers close. The ends of the
# fingers are then 5 mm above the surface, and also a flat plate is between them.
GRIP_HEIGHT = 0.055
# The space between the fingers when they are open.
FINGER_GAP = 0.098
# A part in the hand must go over the parts in the other places.
TRAVEL_HEIGHT = 0.25
# How far a part can be from the center of its place. The arm goes to the real position of the part.
PLACE_TOLERANCE = 0.05
# The yaw joint can turn a little more than half a turn. Directly behind the arm, a small change of
# the position would otherwise change the angle from half a turn to the opposite, and the arm would
# go around its other side.
_MORE_THAN_HALF_A_TURN = 0.1
# Two turns are the same when they differ only because of rounded numbers.
_ROUNDING = 1e-6


type Joints = tuple[float, float, float, float, float]


@dataclass(frozen=True, slots=True)
class HandPose:
    """The point between the fingers. The fingers close along the direction `turn` + 90 degrees."""

    x: float
    y: float
    z: float
    turn: float


class Side(Enum):
    """The side to which the yaw joint turns for a point directly behind the arm."""

    LEFT = "left"
    RIGHT = "right"


@dataclass(frozen=True, slots=True)
class OutOfReach:
    """The arm cannot put its hand at this point."""

    x: float
    y: float
    z: float


def joints_for(pose: HandPose, side: Side = Side.LEFT) -> Joints | OutOfReach:
    """Return the joint positions that put the hand at a pose, with the elbow up.

    The hand is the same after half a turn, so the roll joint uses the smaller angle.
    """
    radius = math.hypot(pose.x, pose.y)
    height = pose.z + TOOL_LENGTH - SHOULDER_HEIGHT
    cos_elbow = (radius**2 + height**2 - UPPER_ARM_LENGTH**2 - FOREARM_LENGTH**2) / (
        2 * UPPER_ARM_LENGTH * FOREARM_LENGTH
    )
    if not -1.0 <= cos_elbow <= 1.0:
        return OutOfReach(pose.x, pose.y, pose.z)
    # 0 is a link that points up, and a positive angle leans forward.
    elbow = math.acos(cos_elbow)
    shoulder = math.atan2(radius, height) - math.atan2(
        FOREARM_LENGTH * math.sin(elbow),
        UPPER_ARM_LENGTH + FOREARM_LENGTH * math.cos(elbow),
    )
    wrist = math.pi - shoulder - elbow
    yaw = _yaw_for(pose.x, pose.y, side)
    # The hand points down, so the roll joint turns it in the opposite direction.
    roll = math.remainder(yaw - pose.turn, math.pi)
    return (yaw, shoulder, elbow, wrist, roll)


def side_between(origin: tuple[float, float], target: tuple[float, float]) -> Side:
    """Return the side with the shorter turn between two points.

    The side is important only when one of the points is directly behind the arm.
    """
    left, right = (
        abs(_yaw_for(*origin, side) - _yaw_for(*target, side)) for side in (Side.LEFT, Side.RIGHT)
    )
    return Side.RIGHT if right < left - _ROUNDING else Side.LEFT


def _yaw_for(x: float, y: float, side: Side) -> float:
    start_of_behind = math.pi - _MORE_THAN_HALF_A_TURN
    direction = math.atan2(y, x)
    if side is Side.LEFT and direction < -start_of_behind:
        return direction + 2 * math.pi
    if side is Side.RIGHT and direction > start_of_behind:
        return direction - 2 * math.pi
    return direction


def reaches(x: float, y: float, surface: float) -> bool:
    """Tell if the arm can take a part from a place, and go above the other parts with it.

    The part can be at the side of the place that is far from the arm.
    """
    radius = math.hypot(x, y) + PLACE_TOLERANCE
    return not any(
        isinstance(joints_for(HandPose(radius, 0.0, surface + height, 0.0)), OutOfReach)
        for height in (GRIP_HEIGHT, TRAVEL_HEIGHT)
    )


def longest_reach(surface: float) -> float:
    """Return how far from the arm the center of a place on a surface can be."""
    farthest = min(
        math.sqrt((UPPER_ARM_LENGTH + FOREARM_LENGTH) ** 2 - above_shoulder**2)
        for above_shoulder in (
            surface + height + TOOL_LENGTH - SHOULDER_HEIGHT
            for height in (GRIP_HEIGHT, TRAVEL_HEIGHT)
        )
    )
    return farthest - PLACE_TOLERANCE


def hand_pose(joints: Joints) -> HandPose:
    """Return where the hand is with these joint positions."""
    yaw, shoulder, elbow, wrist, roll = joints
    forearm = shoulder + elbow
    tool = forearm + wrist
    radius = (
        UPPER_ARM_LENGTH * math.sin(shoulder)
        + FOREARM_LENGTH * math.sin(forearm)
        + TOOL_LENGTH * math.sin(tool)
    )
    height = (
        SHOULDER_HEIGHT
        + UPPER_ARM_LENGTH * math.cos(shoulder)
        + FOREARM_LENGTH * math.cos(forearm)
        + TOOL_LENGTH * math.cos(tool)
    )
    return HandPose(radius * math.cos(yaw), radius * math.sin(yaw), height, yaw - roll)


def _rest_joints() -> Joints:
    joints = joints_for(HandPose(0.40, 0.0, 0.90, 0.0))
    assert not isinstance(joints, OutOfReach)  # noqa: S101 - the point is a constant in the reach
    return joints


# Where the arm is before the run and after each order.
REST_JOINTS = _rest_joints()
