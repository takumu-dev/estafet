import math

import pytest
from estafet_common.arm_kinematics import HandPose, OutOfReach, hand_pose, joints_for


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


def test_the_hand_points_down() -> None:
    joints = joints_for(HandPose(0.5, 0.2, 0.6, 0.0))
    assert not isinstance(joints, OutOfReach)

    _, shoulder, elbow, wrist, _ = joints

    assert shoulder + elbow + wrist == pytest.approx(math.pi)


def test_the_roll_joint_never_turns_more_than_a_quarter() -> None:
    joints = joints_for(HandPose(-0.5, -0.1, 0.6, math.pi / 2 - 0.1))
    assert not isinstance(joints, OutOfReach)

    assert abs(joints[4]) <= math.pi / 2


def test_a_point_that_is_too_far_is_out_of_reach() -> None:
    assert joints_for(HandPose(0.9, 0.0, 0.5, 0.0)) == OutOfReach(0.9, 0.0, 0.5)
