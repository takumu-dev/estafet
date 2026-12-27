import asyncio
from collections.abc import AsyncIterator
from dataclasses import dataclass, field, replace

import grpc
import pytest
from estafet_api import arm_pb2_grpc
from estafet_arm_grpc.mover import Mover, PartPose
from estafet_arm_grpc.orders import MoveFailure, Orders
from estafet_arm_grpc.service import ArmService
from estafet_common import RunClock
from estafet_common.arm_kinematics import REST_JOINTS, Joints, hand_pose
from estafet_common.run_file import Arm, Place

SURFACE = 0.45
HEIGHT = 0.08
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
    "waiting-1": Place("waiting-1", "inspection", "waiting", 4.0, 0.55, SURFACE, 1.57),
    "waiting-2": Place("waiting-2", "inspection", "waiting", 4.15, 0.55, SURFACE, 1.57),
    "inspection-1": Place("inspection-1", "inspection", "machine", 4.7, 0.0, SURFACE, 0.0),
    "behind": Place("behind", "inspection", "machine", 3.3, 0.0, SURFACE, 1.57),
    "dock-1": Place("dock-1", "inspection", "dock", 3.65, -0.65, SURFACE, 1.57),
    "dock-2": Place("dock-2", "inspection", "dock", 4.35, -0.65, SURFACE, 1.57),
    "far-away": Place("far-away", "inspection", "waiting", 9.0, 0.0, SURFACE, 0.0),
}


class FastClock(RunClock):
    """A clock that does not wait. It jumps to the time that somebody waits for."""

    async def wait_until(self, time: float) -> None:
        self.advance_to(time)
        await asyncio.sleep(0)


@dataclass
class FakeHardware:
    """An arm and one part, without physics. The fingers hold a part when they close around it."""

    clock: RunClock
    part_pose: PartPose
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
        self.free.set()

    async def move_joints(self, target: Joints, duration: float) -> Joints | MoveFailure:
        await self.free.wait()
        if self.broken:
            return MoveFailure("The world program is away.")
        await self.clock.sleep(duration)
        before, self.joints = self.joints, target
        if self._holds:
            sideways = abs(before[0] - target[0]) > 0.1
            if self.slips and sideways:
                self._drop()
            else:
                x, y, z = self._hand()
                self.part_pose = replace(self.part_pose, x=x, y=y, z=z - 0.055 + HEIGHT / 2)
        return self.joints

    async def set_finger_force(self, force: float) -> MoveFailure | None:
        if force < 0:
            if not self.stuck:
                self._drop()
            return None
        self.closes += 1
        x, y, z = self._hand()
        pose = self.part_pose
        is_there = abs(pose.x - x) < 0.01 and abs(pose.y - y) < 0.01 and z < SURFACE + HEIGHT
        self._holds = is_there and self.misses == 0
        self.misses = max(0, self.misses - 1)
        return None

    async def part(self, name: str) -> PartPose | MoveFailure:
        return self.part_pose if name == "B1" else MoveFailure(f"The run has no part {name}.")

    def _hand(self) -> tuple[float, float, float]:
        hand = hand_pose(self.joints)
        return hand.x + ARM.x, hand.y + ARM.y, hand.z

    def _drop(self) -> None:
        if self._holds:
            self._holds = False
            self.part_pose = replace(self.part_pose, z=SURFACE + HEIGHT / 2)


@pytest.fixture
def clock() -> FastClock:
    clock = FastClock()
    clock.advance_to(100.0)
    return clock


@pytest.fixture
def hardware(clock: FastClock) -> FakeHardware:
    start = PLACES["waiting-1"]
    # The part is not exactly in the middle of its place.
    pose = PartPose(start.x + 0.02, start.y - 0.01, SURFACE + HEIGHT / 2, start.turn, HEIGHT)
    return FakeHardware(clock, pose)


@pytest.fixture
def mover(clock: FastClock, hardware: FakeHardware) -> Mover:
    return Mover(ARM, PLACES, hardware, clock)


@pytest.fixture
def orders(clock: FastClock, mover: Mover) -> Orders:
    return Orders(clock, mover.move)


@pytest.fixture
async def arm(orders: Orders) -> AsyncIterator[arm_pb2_grpc.ArmAsyncStub]:
    """The API of the arm, on a real connection."""
    server = grpc.aio.server()
    arm_pb2_grpc.add_ArmServicer_to_server(ArmService(orders, PLACES), server)
    port = server.add_insecure_port("127.0.0.1:0")
    await server.start()
    async with grpc.aio.insecure_channel(f"127.0.0.1:{port}") as channel:
        yield arm_pb2_grpc.ArmStub(channel)
    await server.stop(None)
