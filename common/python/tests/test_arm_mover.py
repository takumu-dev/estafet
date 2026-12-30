import math
from dataclasses import replace

import pytest
from estafet_common.arm.mover import Mover
from estafet_common.arm.orders import FailureKind, MoveFailure, MoveOrder, Phase
from estafet_common.arm.testing import FakeHardware, make_clock, make_mover
from estafet_common.arm_kinematics import REST_JOINTS

ORDER = MoveOrder(1, "B1", "waiting-1", "inspection-1")


@pytest.fixture
def hardware() -> FakeHardware:
    return FakeHardware(make_clock())


@pytest.fixture
def mover(hardware: FakeHardware) -> Mover:
    return make_mover(hardware)


async def _move(mover: Mover, order: MoveOrder = ORDER) -> tuple[MoveFailure | None, list[object]]:
    seen: list[object] = []

    def progress(phase: Phase, picks: int) -> None:
        seen.append((phase, picks))

    return await mover.move(order, progress), seen


async def test_the_part_goes_to_the_target_and_the_arm_goes_back_to_its_rest_position(
    mover: Mover, hardware: FakeHardware
) -> None:
    failure, seen = await _move(mover)

    assert failure is None
    assert math.dist((hardware.part_pose.x, hardware.part_pose.y), (4.7, 0.0)) < 0.001
    assert hardware.joints == REST_JOINTS
    assert seen == [(Phase.PICK, 1), (Phase.CARRY, 1), (Phase.PLACE, 1), (Phase.RETURN, 1)]


@pytest.mark.parametrize("target", ["dock-1", "dock-2", "waiting-1"])
async def test_the_arm_does_not_go_around_its_front_from_a_place_behind_it(
    mover: Mover, hardware: FakeHardware, target: str
) -> None:
    hardware.part_pose = replace(hardware.part_pose, x=3.3, y=0.0)
    start = hardware.clock.now

    failure, _ = await _move(mover, MoveOrder(1, "B1", "behind", target))

    assert failure is None
    # The long way to each of these places needs more than 18 seconds.
    assert hardware.clock.now - start < 17.0


async def test_the_arm_tries_again_when_a_pick_misses(mover: Mover, hardware: FakeHardware) -> None:
    hardware.misses = 2

    failure, seen = await _move(mover)

    assert failure is None
    assert seen[:4] == [(Phase.PICK, 1), (Phase.PICK, 2), (Phase.PICK, 3), (Phase.CARRY, 3)]


async def test_the_order_fails_after_three_picks_that_miss(
    mover: Mover, hardware: FakeHardware
) -> None:
    hardware.misses = 10

    failure, _ = await _move(mover)

    assert failure == MoveFailure(
        FailureKind.PICK_MISSED, "The arm did not get the part B1 with 3 picks."
    )
    assert hardware.closes == 3
    assert hardware.joints == REST_JOINTS


async def test_the_order_fails_when_the_part_falls_on_the_way(
    mover: Mover, hardware: FakeHardware
) -> None:
    hardware.slips = True

    failure, _ = await _move(mover)

    assert failure == MoveFailure(FailureKind.PART_LOST, "The arm lost the part B1.")
    assert hardware.joints == REST_JOINTS


async def test_the_order_fails_when_the_part_stays_in_the_hand(
    mover: Mover, hardware: FakeHardware
) -> None:
    hardware.stuck = True

    failure, _ = await _move(mover)

    assert failure == MoveFailure(
        FailureKind.NOT_IN_PLACE, "The part B1 is not in the place inspection-1."
    )


@pytest.mark.parametrize(
    ("order", "kind", "reason"),
    [
        (
            MoveOrder(1, "B1", "waiting-2", "inspection-1"),
            FailureKind.NO_PART,
            "The part B1 is not in the place waiting-2.",
        ),
        (
            MoveOrder(1, "B1", "waiting-1", "far-away"),
            FailureKind.OUT_OF_REACH,
            "The point (9.00, 0.00) is out of the reach of arm-2.",
        ),
        (
            MoveOrder(1, "X9", "waiting-1", "inspection-1"),
            FailureKind.NO_PART,
            "The run has no part X9.",
        ),
    ],
)
async def test_the_order_fails_with_the_reason(
    mover: Mover, order: MoveOrder, kind: FailureKind, reason: str
) -> None:
    failure, _ = await _move(mover, order)

    assert failure == MoveFailure(kind, reason)


async def test_the_order_fails_when_the_world_program_is_away(
    mover: Mover, hardware: FakeHardware
) -> None:
    hardware.broken = True

    failure, _ = await _move(mover)

    assert failure == MoveFailure(FailureKind.FAULT, "The world program is away.")
