import json
import math
from pathlib import Path

import pytest
from estafet_common.arm_kinematics import (
    HandPose,
    OutOfReach,
    Side,
    hand_pose,
    joints_for,
    longest_reach,
    reaches,
    side_between,
)


@pytest.mark.parametrize("x", [-0.6, 0.3, 0.7])
@pytest.mark.parametrize("y", [-0.375, 0.0, 0.3])
@pytest.mark.parametrize("z", [0.505, 0.70])
@pytest.mark.parametrize("turn", [0.0, 0.4, math.pi / 2])
def test_the_joints_put_the_hand_at_the_pose(x: float, y: float, z: float, turn: float) -> None:
    joints = joints_for(HandPose(x, y, z, turn))
    assert not isinstance(joints, OutOfReach)

    result = hand_pose(joints)

    assert (result.x, result.y, result.z) == pytest.approx((x, y, z))
    # The hand is the same after half a turn.
    assert math.remainder(result.turn - turn, math.pi) == pytest.approx(0.0, abs=1e-9)


def test_the_joints_are_the_same_as_in_the_examples_for_all_languages() -> None:
    file = Path(__file__).parents[3] / "api" / "world" / "arm-poses.json"
    for example in json.loads(file.read_text())["examples"]:
        joints = joints_for(HandPose(**example["pose"]))

        if example["joints"] is None:
            assert isinstance(joints, OutOfReach)
        else:
            assert joints == pytest.approx(example["joints"])


def test_the_hand_points_down() -> None:
    joints = joints_for(HandPose(0.5, 0.2, 0.6, 0.0))
    assert not isinstance(joints, OutOfReach)

    _, shoulder, elbow, wrist, _ = joints

    assert shoulder + elbow + wrist == pytest.approx(math.pi)


def test_the_roll_joint_never_turns_more_than_a_quarter() -> None:
    joints = joints_for(HandPose(-0.5, -0.1, 0.6, math.pi / 2 - 0.1))
    assert not isinstance(joints, OutOfReach)

    assert abs(joints[4]) <= math.pi / 2


@pytest.mark.parametrize("y", [-0.01, 0.0, 0.01])
def test_the_arm_turns_to_the_given_side_for_a_point_behind_it(y: float) -> None:
    left = joints_for(HandPose(-0.7, y, 0.6, 0.0), Side.LEFT)
    right = joints_for(HandPose(-0.7, y, 0.6, 0.0), Side.RIGHT)
    assert not isinstance(left, OutOfReach)
    assert not isinstance(right, OutOfReach)

    assert (left[0], right[0]) == pytest.approx((math.pi, -math.pi), abs=0.02)
    assert hand_pose(left).x == pytest.approx(hand_pose(right).x)


def test_the_side_has_no_effect_for_other_points() -> None:
    pose = HandPose(-0.35, -0.65, 0.6, 0.0)

    assert joints_for(pose, Side.LEFT) == joints_for(pose, Side.RIGHT)


@pytest.mark.parametrize(
    ("origin", "target", "side"),
    [
        ((-0.7, 0.0), (0.0, 0.55), Side.LEFT),
        ((-0.7, 0.0), (-0.35, -0.65), Side.RIGHT),
        ((0.35, -0.65), (-0.7, 0.0), Side.RIGHT),
        # Only the target is directly behind the arm, and the origin is a little to the left.
        ((-0.6, 0.065), (-0.7, -0.069), Side.LEFT),
        ((-0.7, 0.01), (-0.7, -0.01), Side.LEFT),
        ((0.7, 0.0), (0.0, -0.55), Side.LEFT),
    ],
)
def test_the_side_gives_the_shorter_turn(
    origin: tuple[float, float], target: tuple[float, float], side: Side
) -> None:
    assert side_between(origin, target) is side


def test_a_point_that_is_too_far_is_out_of_reach() -> None:
    assert joints_for(HandPose(0.9, 0.0, 0.5, 0.0)) == OutOfReach(0.9, 0.0, 0.5)


@pytest.mark.parametrize(
    ("x", "surface", "is_in_reach"),
    [
        (0.7, 0.45, True),
        # The arm can reach the center of the place, but not a part at its far side.
        (0.77, 0.45, False),
        # The arm can take the part, but not lift it above the other parts.
        (0.82, 0.45, False),
        # The arm can go above the place, but not down to the part.
        (0.8, 0.0, False),
    ],
)
def test_a_place_is_in_reach_when_the_arm_can_take_a_part_and_lift_it(
    x: float, surface: float, *, is_in_reach: bool
) -> None:
    assert reaches(x, 0.0, surface) == is_in_reach


@pytest.mark.parametrize("surface", [0.30, 0.45, 0.60])
def test_the_longest_reach_is_the_border_of_what_the_arm_reaches(surface: float) -> None:
    reach = longest_reach(surface)
    assert reaches(reach - 0.001, 0.0, surface)
    assert not reaches(reach + 0.001, 0.0, surface)
