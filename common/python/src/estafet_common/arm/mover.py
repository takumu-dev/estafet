"""The movements of an arm for one order."""

import math
from collections.abc import Callable
from dataclasses import dataclass
from typing import Protocol

from estafet_common import RunClock
from estafet_common.arm.orders import FailureKind, MoveFailure, MoveOrder, Phase, Progress
from estafet_common.arm_kinematics import (
    GRIP_HEIGHT,
    PLACE_TOLERANCE,
    REST_JOINTS,
    TRAVEL_HEIGHT,
    HandPose,
    Joints,
    OutOfReach,
    Side,
    hand_pose,
    joints_for,
    side_between,
)
from estafet_common.run_file import Arm, Place

MAX_PICKS = 3
# With 30 N, some parts tilt between the fingers.
CLOSE_FORCE = 60.0
_OPEN_FORCE = -10.0
_CLOSE_SECONDS = 0.5
_OPEN_SECONDS = 0.4
# The fastest joint speeds, in radians per second.
_TRAVEL_SPEED = 1.2
_VERTICAL_SPEED = 0.6
_MIN_DURATION = 0.3
# The highest speed of a smooth movement is this much more than its average speed.
_PEAK_TO_AVERAGE = 1.875
# The part falls the last 3 mm, so that the arm does not push it into the surface.
_RELEASE_HEIGHT = 0.058
# How far a part can be from the correct point in the hand.
_HOLD_TOLERANCE = 0.03
# How far the lower side of a part can be from the surface.
_HEIGHT_TOLERANCE = 0.02


@dataclass(frozen=True, slots=True)
class PartPose:
    """The real center of a part, the direction of its long side, and its height."""

    x: float
    y: float
    z: float
    turn: float
    height: float


class WorldLink(Protocol):
    """The hardware of the arm."""

    async def move_joints(self, target: Joints, duration: float) -> Joints | MoveFailure:
        """Move the joints, and return their real positions at the end."""

    async def set_finger_force(self, force: float) -> MoveFailure | None:
        """Close the fingers with a positive force, or open them with a negative force."""

    async def part(self, name: str) -> PartPose | MoveFailure:
        """Read the real position of a part."""


class Mover:
    """Moves parts between the places of one arm."""

    def __init__(
        self, arm: Arm, places: dict[str, Place], link: WorldLink, clock: RunClock
    ) -> None:
        """Take the places in the reach of the arm."""
        self._arm = arm
        self._places = places
        self._link = link
        self._clock = clock
        self._target = REST_JOINTS
        self._hand = hand_pose(REST_JOINTS)
        self._side = Side.LEFT

    async def move(self, order: MoveOrder, progress: Progress) -> MoveFailure | None:
        """Do one order. The places in the order must exist."""
        origin, target = self._places[order.origin], self._places[order.target]
        self._side = side_between(self._from_arm(origin), self._from_arm(target))
        picks = await self._pick(order.part, origin, progress)
        failure = (
            picks
            if isinstance(picks, MoveFailure)
            else await self._put(order.part, target, lambda phase: progress(phase, picks))
        )
        if failure is not None:
            # The arm must not stay in the way of others after a failure.
            await self._open()
        way_back = await self._go(REST_JOINTS, _TRAVEL_SPEED)
        return failure or way_back

    def _from_arm(self, place: Place) -> tuple[float, float]:
        return place.x - self._arm.x, place.y - self._arm.y

    async def _pick(self, part: str, origin: Place, progress: Progress) -> int | MoveFailure:
        """Try to take a part. Return how many picks were necessary."""
        for picks in range(1, MAX_PICKS + 1):
            progress(Phase.PICK, picks)
            holds = await self._try_pick(part, origin)
            if isinstance(holds, MoveFailure):
                return holds
            if holds:
                return picks
        return MoveFailure(
            FailureKind.PICK_MISSED,
            f"The arm did not get the part {part} with {MAX_PICKS} picks.",
        )

    async def _try_pick(self, part: str, origin: Place) -> bool | MoveFailure:
        pose = await self._part_in(origin, part, FailureKind.NO_PART)
        if isinstance(pose, MoveFailure):
            return pose
        failure = (
            await self._open()
            or await self._go_above(pose, origin)
            or await self._lower(pose, origin, GRIP_HEIGHT)
            or await self._close()
            or await self._lift(pose, origin)
        )
        return await self._holds(part) if failure is None else failure

    async def _put(
        self, part: str, target: Place, progress: Callable[[Phase], None]
    ) -> MoveFailure | None:
        progress(Phase.CARRY)
        failure = await self._go_above(target, target)
        if failure is not None:
            return failure
        holds = await self._holds(part)
        if isinstance(holds, MoveFailure):
            return holds
        if not holds:
            return MoveFailure(FailureKind.PART_LOST, f"The arm lost the part {part}.")
        progress(Phase.PLACE)
        failure = (
            await self._lower(target, target, _RELEASE_HEIGHT)
            or await self._open()
            or await self._lift(target, target)
        )
        if failure is not None:
            return failure
        pose = await self._part_in(target, part, FailureKind.NOT_IN_PLACE)
        if isinstance(pose, MoveFailure):
            return pose
        progress(Phase.RETURN)
        return None

    async def _part_in(
        self, place: Place, part: str, absence: FailureKind
    ) -> PartPose | MoveFailure:
        """Return the real position of a part that must be in a place."""
        pose = await self._link.part(part)
        if isinstance(pose, MoveFailure):
            return pose
        distance = math.dist((pose.x, pose.y), (place.x, place.y))
        height = pose.z - pose.height / 2 - place.z
        if distance > PLACE_TOLERANCE or abs(height) > _HEIGHT_TOLERANCE:
            return MoveFailure(absence, f"The part {part} is not in the place {place.name}.")
        return pose

    async def _holds(self, part: str) -> bool | MoveFailure:
        """Tell if the part is between the fingers."""
        pose = await self._link.part(part)
        if isinstance(pose, MoveFailure):
            return pose
        bottom = pose.z - pose.height / 2
        return (
            math.dist((pose.x, pose.y), (self._hand.x, self._hand.y)) <= _HOLD_TOLERANCE
            and abs(self._hand.z - GRIP_HEIGHT - bottom) <= _HOLD_TOLERANCE
        )

    async def _go_above(self, point: PartPose | Place, place: Place) -> MoveFailure | None:
        return await self._go_to(point, place.z + TRAVEL_HEIGHT, _TRAVEL_SPEED)

    async def _lift(self, point: PartPose | Place, place: Place) -> MoveFailure | None:
        return await self._go_to(point, place.z + TRAVEL_HEIGHT, _VERTICAL_SPEED)

    async def _lower(
        self, point: PartPose | Place, place: Place, height: float
    ) -> MoveFailure | None:
        return await self._go_to(point, place.z + height, _VERTICAL_SPEED)

    async def _go_to(self, point: PartPose | Place, z: float, speed: float) -> MoveFailure | None:
        """Put the hand at a point. The fingers close across the long side of the part."""
        pose = HandPose(point.x - self._arm.x, point.y - self._arm.y, z, point.turn)
        joints = joints_for(pose, self._side)
        if isinstance(joints, OutOfReach):
            return MoveFailure(
                FailureKind.OUT_OF_REACH,
                f"The point ({point.x:.2f}, {point.y:.2f}) is out of the reach of "
                f"{self._arm.name}.",
            )
        return await self._go(joints, speed)

    async def _go(self, target: Joints, speed: float) -> MoveFailure | None:
        way = max(abs(b - a) for a, b in zip(self._target, target, strict=True))
        duration = max(_MIN_DURATION, _PEAK_TO_AVERAGE * way / speed)
        result = await self._link.move_joints(target, duration)
        if isinstance(result, MoveFailure):
            return result
        self._target = target
        hand = hand_pose(result)
        self._hand = HandPose(hand.x + self._arm.x, hand.y + self._arm.y, hand.z, hand.turn)
        return None

    async def _close(self) -> MoveFailure | None:
        failure = await self._link.set_finger_force(CLOSE_FORCE)
        if failure is None:
            await self._clock.sleep(_CLOSE_SECONDS)
        return failure

    async def _open(self) -> MoveFailure | None:
        failure = await self._link.set_finger_force(_OPEN_FORCE)
        if failure is None:
            await self._clock.sleep(_OPEN_SECONDS)
        return failure
