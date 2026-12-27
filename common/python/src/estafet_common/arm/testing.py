"""An arm without physics for the tests of the arm programs."""

import asyncio
from dataclasses import dataclass, field, replace

from estafet_common import RunClock
from estafet_common.arm.mover import Mover, PartPose
from estafet_common.arm.orders import FailureKind, MoveFailure, Orders
from estafet_common.arm_kinematics import REST_JOINTS, Joints, hand_pose
from estafet_common.run_file import Arm, Place

_SURFACE = 0.45
_HEIGHT = 0.08
# How far the part can be from the middle of the hand when the fingers close.
_GRIP_TOLERANCE = 0.01
# A turn of the yaw joint that takes the part to a different place.
_SIDEWAYS = 0.1
ARM = Arm(
    name="arm-2",
    area="inspection",
    plugin="arm-grpc",
    vendor="Ostrimek",
    model="T6",
    address="http://arm-2:50051",
    settings={},
    accepted_types=("B",),
    x=4.0,
    y=0.0,
)
PLACES = {
    "waiting-1": Place("waiting-1", "inspection", "waiting", 4.0, 0.55, _SURFACE, 1.57),
    "waiting-2": Place("waiting-2", "inspection", "waiting", 4.15, 0.55, _SURFACE, 1.57),
    "inspection-1": Place("inspection-1", "inspection", "machine", 4.7, 0.0, _SURFACE, 0.0),
    "behind": Place("behind", "inspection", "machine", 3.3, 0.0, _SURFACE, 1.57),
    "dock-1": Place("dock-1", "inspection", "dock", 3.65, -0.65, _SURFACE, 1.57),
    "dock-2": Place("dock-2", "inspection", "dock", 4.35, -0.65, _SURFACE, 1.57),
    "machine-1": Place("machine-1", "inspection", "machine", 4.6, 0.3, _SURFACE, 0.0),
    "far-away": Place("far-away", "inspection", "waiting", 9.0, 0.0, _SURFACE, 0.0),
}


class FastClock(RunClock):
    """A clock that does not wait. It jumps to the time that somebody waits for."""

    async def wait_until(self, time: float) -> None:
        """Move the clock to this time."""
        self.advance_to(time)
        await asyncio.sleep(0)


@dataclass
class FakeHardware:
    """An arm and the part B1 in the place waiting-1.

    The fingers hold the part when they close around it.
    """

    clock: FastClock
    # The part is not exactly in the middle of its place.
    part_pose: PartPose = field(
        default_factory=lambda: PartPose(
            PLACES["waiting-1"].x + 0.02,
            PLACES["waiting-1"].y - 0.01,
            _SURFACE + _HEIGHT / 2,
            PLACES["waiting-1"].turn,
            _HEIGHT,
        )
    )
    joints: Joints = REST_JOINTS
    closes: int = 0
    # The next picks that miss the part.
    misses: int = 0
    # The part falls when the arm carries it.
    slips: bool = False
    broken: bool = False
    # The fingers do not open.
    stuck: bool = False
    # While this event is not set, the arm stands still.
    free: asyncio.Event = field(default_factory=asyncio.Event)
    _holds: bool = False

    def __post_init__(self) -> None:
        """Let the arm move."""
        self.free.set()

    async def move_joints(self, target: Joints, duration: float) -> Joints | MoveFailure:
        """Move the joints exactly to the target."""
        await self.free.wait()
        if self.broken:
            return MoveFailure(FailureKind.FAULT, "The world program is away.")
        await self.clock.sleep(duration)
        before, self.joints = self.joints, target
        if self._holds:
            sideways = abs(before[0] - target[0]) > _SIDEWAYS
            if self.slips and sideways:
                self._drop()
            else:
                x, y, z = self._hand()
                self.part_pose = replace(self.part_pose, x=x, y=y, z=z - 0.055 + _HEIGHT / 2)
        return self.joints

    async def set_finger_force(self, force: float) -> MoveFailure | None:
        """Take the part when it is between the fingers, or drop it."""
        if force < 0:
            if not self.stuck:
                self._drop()
            return None
        self.closes += 1
        x, y, z = self._hand()
        pose = self.part_pose
        distance = max(abs(pose.x - x), abs(pose.y - y))
        is_there = distance < _GRIP_TOLERANCE and z < _SURFACE + _HEIGHT
        self._holds = is_there and self.misses == 0
        self.misses = max(0, self.misses - 1)
        return None

    async def part(self, name: str) -> PartPose | MoveFailure:
        """Return where the only part is."""
        if name != "B1":
            return MoveFailure(FailureKind.NO_PART, f"The run has no part {name}.")
        return self.part_pose

    def _hand(self) -> tuple[float, float, float]:
        hand = hand_pose(self.joints)
        return hand.x + ARM.x, hand.y + ARM.y, hand.z

    def _drop(self) -> None:
        if self._holds:
            self._holds = False
            self.part_pose = replace(self.part_pose, z=_SURFACE + _HEIGHT / 2)


def make_clock() -> FastClock:
    """Return a clock of a run that started some time ago."""
    clock = FastClock()
    clock.advance_to(100.0)
    return clock


def make_mover(hardware: FakeHardware) -> Mover:
    """Return the movements of the arm with this hardware."""
    return Mover(ARM, PLACES, hardware, hardware.clock)


def make_orders(hardware: FakeHardware) -> Orders:
    """Return the orders of the arm with this hardware."""
    return Orders(hardware.clock, make_mover(hardware).move)
