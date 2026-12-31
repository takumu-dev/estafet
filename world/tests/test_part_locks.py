"""Which object holds each part, with simple robots that go exactly to their targets."""

import asyncio
import logging
import math
from collections.abc import AsyncIterator, Callable, Coroutine
from dataclasses import dataclass, replace
from pathlib import Path

import pytest
from estafet_common import RunClock
from estafet_common.arm.mover import CLOSE_FORCE, MAX_PICKS, Mover
from estafet_common.arm.mover import PartPose as SeenPart
from estafet_common.arm.orders import FailureKind, MoveFailure, MoveOrder
from estafet_common.arm_kinematics import (
    FINGER_GAP,
    GRIP_HEIGHT,
    REST_JOINTS,
    HandPose,
    Joints,
    OutOfReach,
    hand_pose,
    joints_for,
)
from estafet_common.part_locks import holder_links
from estafet_common.run_file import Part, Place, RunFile, read_run_file
from estafet_common.storage_axes import START_POSITIONS, AxisPositions
from estafet_common.vehicle_shape import TRAY_HEIGHT
from estafet_world.holders import grippers_of, stands_of
from estafet_world.part_locks import PartLocks
from estafet_world.simulation import FingerForce, PartPose, Poses, VehiclePose
from estafet_world.storage_hardware import StorageHardware
from estafet_world.world import World

EXAMPLES = Path(__file__).parents[2] / "api/run-file"
ARM, FORK, VEHICLE = "arm-2", "storage-robot-1", "vehicle-1"
STEP = 0.01
# How far a finger goes in one step.
FINGER_STEP = 0.002
GRAVITY = 9.8
# The simulator reports the positions of the parts after each third step.
STEPS_OF_A_REPORT = 3


def _factory() -> RunFile:
    """Return one area with an arm, a storage rack and two vehicles. It has one part, B1."""
    run = read_run_file(EXAMPLES / "example-with-storage.json")
    with_vehicles = read_run_file(EXAMPLES / "example-with-vehicles.json")
    assert isinstance(run, RunFile)
    assert isinstance(with_vehicles, RunFile)
    docks = [place for place in with_vehicles.places if place.name.startswith("inspection-dock")]
    parts = tuple(replace(part, start="waiting-1") for part in run.parts)
    return replace(run, places=(*run.places, *docks), fleet=with_vehicles.fleet, parts=parts)


@dataclass(frozen=True)
class Frame:
    """The position and the direction of an object that can hold a part."""

    x: float
    y: float
    z: float
    turn: float

    def seen(self, pose: PartPose) -> PartPose:
        """Return a pose in this frame."""
        x, y = pose.x - self.x, pose.y - self.y
        cos, sin = math.cos(self.turn), math.sin(self.turn)
        return PartPose(
            x * cos + y * sin, y * cos - x * sin, pose.z - self.z, pose.turn - self.turn
        )

    def out(self, pose: PartPose) -> PartPose:
        """Return a pose of this frame in the factory."""
        cos, sin = math.cos(self.turn), math.sin(self.turn)
        return PartPose(
            self.x + pose.x * cos - pose.y * sin,
            self.y + pose.x * sin + pose.y * cos,
            self.z + pose.z,
            self.turn + pose.turn,
        )


class FakeFactory:
    """Robots and locks without forces.

    Only a lock carries a part to the side. A part without a lock falls until something is below it.
    When the fingers touch a part, they push it to the middle of the hand. A second lock on a part
    is an error.
    """

    def __init__(self, run: RunFile) -> None:
        self.clock = RunClock()
        self.run = run
        self.part: Part = run.parts[0]
        self.places = {place.name: place for place in run.places}
        start = self.places[self.part.start]
        self.pose = PartPose(start.x, start.y, start.z + self.part.height / 2 + 0.001, start.turn)
        self.vehicle = VehiclePose(*self._dock_of_vehicle())
        self.fork = START_POSITIONS
        # The hand goes so far beside its target.
        self.hand_error = 0.0
        # The fingers stop here, also when they do not touch a part.
        self.finger_limit = (FINGER_GAP - 0.01) / 2
        # An object below the part, that belongs to no place. It has this height.
        self.box_below = 0.0
        self.force = FingerForce(0.0, 0.0)
        self.locked_to: str | None = None
        self.changes: list[tuple[str, str]] = []
        self.answers = True
        self.on_step: Callable[[], None] = lambda: None
        self._joints: Joints = REST_JOINTS
        self._finger = 0.0
        self._fall_speed = 0.0
        self._steps = 0
        self._in_holder = self.pose
        self._commands: list[tuple[str, str]] = []
        self._poses = self._read()

    # The world program uses these functions.

    def command_joints(self, arm: str, joints: Joints) -> None:
        assert arm == ARM
        self._joints = joints

    def joints(self, arm: str) -> Joints:
        assert arm == ARM
        pose = hand_pose(self._joints)
        joints = joints_for(HandPose(pose.x + self.hand_error, pose.y, pose.z, pose.turn))
        assert not isinstance(joints, OutOfReach)
        return joints

    def command_fingers(self, arm: str, force: float) -> None:
        assert arm == ARM
        self.force = FingerForce(force, self.clock.now)

    def finger_force(self, arm: str) -> FingerForce:
        assert arm == ARM
        return self.force

    def finger_ways(self, arm: str) -> tuple[float, float]:
        assert arm == ARM
        return self._finger, self._finger

    def command_axes(self, robot: str, positions: AxisPositions) -> None:
        assert robot == FORK
        self.fork = positions

    def axes(self, robot: str) -> AxisPositions:
        assert robot == FORK
        return self.fork

    def command_vehicle(self, vehicle: str, speed: float, turn_speed: float) -> None:
        raise NotImplementedError

    def vehicle_pose(self, vehicle: str) -> VehiclePose:
        return self._poses.vehicles[vehicle]

    def part_pose(self, part: str) -> PartPose:
        return self._poses.parts[part]

    def poses(self) -> Poses:
        return self._poses

    def close_lock(self, holder: str, part: str) -> None:
        assert part == self.part.name
        self._commands.append(("close", holder))

    def open_lock(self, holder: str, part: str) -> None:
        assert part == self.part.name
        self._commands.append(("open", holder))

    def lock_is_closed(self, holder: str, part: str) -> bool:
        assert part == self.part.name
        return self.locked_to == holder

    # The tests use these functions.

    async def finish[T](self, work: Coroutine[None, None, T]) -> T:
        """Move the clock until the work is done."""
        task = asyncio.ensure_future(work)
        while not task.done():
            await self.run_for(STEP)
        return task.result()

    async def run_for(self, seconds: float) -> None:
        """Continue in steps."""
        for _ in range(round(seconds / STEP)):
            self._step()
            self.clock.advance_to(self.clock.now + STEP + 1e-6)
            for _ in range(5):
                await asyncio.sleep(0)

    def put(self, x: float, y: float, z: float) -> None:
        """Put the part somewhere, with its lower side at this height."""
        self.pose = replace(self.pose, x=x, y=y, z=z + self.part.height / 2)
        self._poses = self._read()

    def _step(self) -> None:
        self.on_step()
        if self.answers:
            for command, holder in self._commands:
                self._obey(command, holder)
            self._commands.clear()
        if self.locked_to is not None:
            self.pose = self._frame(self.locked_to).out(self._in_holder)
        else:
            self._fall()
        self._move_fingers()
        self._steps += 1
        if self._steps % STEPS_OF_A_REPORT == 0:
            self._poses = self._read()

    def _obey(self, command: str, holder: str) -> None:
        if command == "close":
            assert self.locked_to is None, "The part has two locks."
            self._in_holder = self._frame(holder).seen(self.pose)
            self.locked_to = holder
        else:
            assert self.locked_to == holder
            self.locked_to = None
        self.changes.append((command, holder))

    def _fall(self) -> None:
        """Let the part fall, or let the fork lift it."""
        bottom = self.pose.z - self.part.height / 2
        surfaces = [place for place in self.places.values() if place.type != "dock"]
        floors = [
            0.0,
            self.box_below,
            *(place.z for place in surfaces if self._is_above(place.x, place.y)),
        ]
        if self._is_above(self.vehicle.x, self.vehicle.y):
            floors.append(TRAY_HEIGHT)
        fork = self._frame(FORK)
        if self._is_above(fork.x, fork.y, 0.03) and fork.z <= bottom + 0.02:
            floors.append(fork.z)
        floor = max(height for height in floors if height <= bottom + 0.02)
        is_held = self.force.force > 0 and self._finger_space() <= self.part.width + 1e-6
        self._fall_speed = 0.0 if is_held or bottom <= floor else self._fall_speed + GRAVITY * STEP
        bottom = max(floor, bottom - self._fall_speed * STEP)
        self.pose = replace(self.pose, z=bottom + self.part.height / 2)

    def _is_above(self, x: float, y: float, size: float = 0.07) -> bool:
        return math.dist((x, y), (self.pose.x, self.pose.y)) <= size

    def _finger_space(self) -> float:
        return FINGER_GAP - 2 * self._finger

    def _move_fingers(self) -> None:
        if self.force.force <= 0:
            self._finger = max(0.0, self._finger - FINGER_STEP)
            return
        hand = self._frame(ARM)
        # The part is between the fingers when the hand is around it.
        is_around = self._is_above(hand.x, hand.y, 0.02) and abs(hand.z - self.pose.z) < 0.08
        limit = (FINGER_GAP - self.part.width) / 2 if is_around else self.finger_limit
        self._finger = min(limit, self.finger_limit, self._finger + FINGER_STEP)
        if is_around and self._finger == limit and self.locked_to is None:
            self.pose = replace(self.pose, x=hand.x, y=hand.y)

    def _frame(self, holder: str) -> Frame:
        if holder == ARM:
            arm, hand = self.run.arms[0], hand_pose(self.joints(ARM))
            return Frame(arm.x + hand.x, arm.y + hand.y, hand.z, hand.turn)
        if holder == FORK:
            robot = self.run.storage_robots[0]
            cos, sin = math.cos(robot.turn), math.sin(robot.turn)
            along, height, reach = self.fork
            x, y = reach * cos + along * sin, reach * sin - along * cos
            return Frame(robot.x + x, robot.y + y, height, robot.turn)
        if holder == VEHICLE:
            return Frame(self.vehicle.x, self.vehicle.y, 0.0, self.vehicle.turn)
        return Frame(0.0, 0.0, 0.0, 0.0)

    def _dock_of_vehicle(self) -> tuple[float, float, float]:
        dock = self.places["inspection-dock-1"]
        # The vehicle does not stop exactly in the dock.
        return dock.x + 0.004, dock.y - 0.003, dock.turn

    def _read(self) -> Poses:
        other = VehiclePose(20.0, 20.0, 0.0)
        return Poses(self.clock.now, {"B1": self.pose}, {VEHICLE: self.vehicle, "vehicle-2": other})


class ArmLink:
    """The link of the arm program to the world program, without a network."""

    def __init__(self, world: World) -> None:
        self._world = world

    async def move_joints(self, target: Joints, duration: float) -> Joints | MoveFailure:
        joints = await self._world.move_joints(ARM, target, duration)
        assert isinstance(joints, tuple)
        return joints

    async def set_finger_force(self, force: float) -> MoveFailure | None:
        self._world.set_finger_force(ARM, force)
        return None

    async def part(self, name: str) -> SeenPart | MoveFailure:
        result = self._world.part(name)
        assert isinstance(result, tuple)
        part, pose = result
        return SeenPart(pose.x, pose.y, pose.z, pose.turn, part.height)


@dataclass
class Cell:
    """The factory with all locks, and the programs that use it."""

    factory: FakeFactory
    locks: PartLocks
    arm: Mover
    storage: StorageHardware

    async def move(self, origin: str, target: str) -> MoveFailure | None:
        order = MoveOrder(1, "B1", origin, target)
        return await self.factory.finish(self.arm.move(order, lambda *_: None))

    async def move_fork(self, seconds: float = 1.0, **axes: float) -> None:
        target = self.factory.fork._replace(**axes)
        await self.factory.finish(self.storage.move(FORK, target, seconds))

    def fork_at(self, place: Place) -> dict[str, float]:
        """Return the positions of the fork for a place, without the height."""
        robot = self.factory.run.storage_robots[0]
        x, y = place.x - robot.x, place.y - robot.y
        cos, sin = math.cos(robot.turn), math.sin(robot.turn)
        return {"along": x * sin - y * cos, "reach": x * cos + y * sin}


@pytest.fixture
async def cell() -> AsyncIterator[Cell]:
    """Return the factory after its start. The part is locked to its first place."""
    run = _factory()
    factory = FakeFactory(run)
    locks = PartLocks(run.parts, grippers_of(run, factory, factory), stands_of(run), factory)
    assert await factory.finish(locks.lock_all(2.0)) == []
    holding = asyncio.create_task(locks.repeat())
    world = World(run, factory)
    arm = Mover(run.arms[0], factory.places, ArmLink(world), factory.clock)
    yield Cell(factory, locks, arm, StorageHardware(run.storage_robots, factory))
    if holding.done():
        holding.result()
    holding.cancel()


def _errors(caplog: pytest.LogCaptureFixture) -> list[str]:
    return [record.getMessage() for record in caplog.records if record.levelno >= logging.ERROR]


async def test_a_part_gets_a_lock_when_it_stands_in_its_first_place(cell: Cell) -> None:
    assert cell.locks.holder_of("B1") == "waiting-1"
    assert cell.factory.changes == [("close", "waiting")]
    # The part starts 1 mm above the surface, and the lock does not keep it there.
    assert cell.factory.pose.z == pytest.approx(0.45 + 0.04)


async def test_a_part_that_does_not_stand_in_a_place_has_no_lock_after_the_start(
    caplog: pytest.LogCaptureFixture,
) -> None:
    run = _factory()
    factory = FakeFactory(run)
    place = factory.places["waiting-1"]
    factory.put(place.x, place.y - 0.06, place.z)
    locks = PartLocks(run.parts, grippers_of(run, factory, factory), stands_of(run), factory)

    assert await factory.finish(locks.lock_all(1.0)) == ["B1"]

    assert factory.changes == []
    [error] = _errors(caplog)
    assert error == (
        "The part B1 stands still, but is in no place: waiting-1, "
        "60.0 mm from the correct position."
    )


async def test_the_arm_takes_the_lock_and_gives_it_to_the_next_place(
    cell: Cell, caplog: pytest.LogCaptureFixture
) -> None:
    caplog.set_level(logging.INFO)
    heights: list[float] = []
    cell.factory.on_step = lambda: heights.append(cell.factory.pose.z)

    assert await cell.move("waiting-1", "inspection-1") is None

    assert cell.locks.holder_of("B1") == "inspection-1"
    assert cell.factory.changes == [
        ("close", "waiting"),
        ("open", "waiting"),
        ("close", ARM),
        ("open", ARM),
        ("close", "inspection-1"),
    ]
    assert max(heights) > 0.6
    # The part never falls lower than the surfaces.
    assert min(heights) == pytest.approx(0.49)
    messages = [(record.getMessage(), record.__dict__["part"]) for record in caplog.records]
    assert messages == [
        ("The part B1 is released: waiting-1, 0.0 mm from the correct position.", "B1"),
        ("The part B1 is locked: arm-2, 0.0 mm from the correct position.", "B1"),
        ("The part B1 is released: arm-2, 0.0 mm from the correct position.", "B1"),
        ("The part B1 is locked: inspection-1, 0.0 mm from the correct position.", "B1"),
    ]


async def test_a_pick_beside_the_part_makes_no_lock_and_the_order_fails_after_three_picks(
    cell: Cell, caplog: pytest.LogCaptureFixture
) -> None:
    before = cell.factory.pose
    cell.factory.hand_error = 0.015

    failure = await cell.move("waiting-1", "inspection-1")

    assert failure is not None
    assert failure.kind is FailureKind.PICK_MISSED
    assert cell.factory.changes == [("close", "waiting")]
    assert cell.locks.holder_of("B1") == "waiting-1"
    assert cell.factory.pose == before
    assert len(_errors(caplog)) == MAX_PICKS
    [error] = set(_errors(caplog))
    assert error == (
        "The part B1 is the nearest one, but is not between the fingers: arm-2, "
        "15.0 mm from the correct position."
    )


async def test_the_arm_takes_the_part_with_the_second_pick_after_a_miss(cell: Cell) -> None:
    cell.factory.hand_error = 0.015
    picks: list[int] = []

    def progress(_phase: object, count: int) -> None:
        picks.append(count)
        cell.factory.hand_error = 0.015 if count == 1 else 0.0

    order = MoveOrder(1, "B1", "waiting-1", "inspection-1")
    assert await cell.factory.finish(cell.arm.move(order, progress)) is None

    assert max(picks) == 2
    assert cell.locks.holder_of("B1") == "inspection-1"


async def _close_the_hand_around_the_part(cell: Cell, turn: float = 0.0) -> None:
    """Put the hand around the part in its first place, and close the fingers."""
    factory = cell.factory
    place, arm = factory.places["waiting-1"], factory.run.arms[0]
    joints = joints_for(
        HandPose(place.x - arm.x, place.y - arm.y, place.z + GRIP_HEIGHT, place.turn + turn)
    )
    assert not isinstance(joints, OutOfReach)
    factory.command_joints(ARM, joints)
    await factory.run_for(0.1)
    factory.command_fingers(ARM, CLOSE_FORCE)
    await factory.run_for(0.7)


async def test_a_part_goes_back_to_its_place_when_the_fingers_do_not_touch_it(cell: Cell) -> None:
    cell.factory.finger_limit = 0.02

    await _close_the_hand_around_the_part(cell)

    assert cell.locks.holder_of("B1") == "waiting-1"
    # The place released the part, because the fingers can move it a little.
    assert cell.factory.changes == [("close", "waiting"), ("open", "waiting"), ("close", "waiting")]


async def test_a_hand_that_is_turned_does_not_take_the_part(cell: Cell) -> None:
    await _close_the_hand_around_the_part(cell, turn=0.3)

    assert cell.locks.holder_of("B1") == "waiting-1"
    assert cell.factory.changes == [("close", "waiting")]


@pytest.mark.parametrize("steps", range(STEPS_OF_A_REPORT))
async def test_the_hand_gets_the_lock_after_the_fingers_pushed_the_part(
    cell: Cell, caplog: pytest.LogCaptureFixture, steps: int
) -> None:
    caplog.set_level(logging.INFO)
    cell.factory.hand_error = 0.006
    # The fingers can touch the part at each time between two reports of its position.
    await cell.factory.run_for(steps * STEP)

    await _close_the_hand_around_the_part(cell)

    assert cell.locks.holder_of("B1") == ARM
    assert [record.getMessage() for record in caplog.records] == [
        "The part B1 is released: waiting-1, 0.0 mm from the correct position.",
        # The last report from before the push is too old.
        "The part B1 is locked: arm-2, 0.0 mm from the correct position.",
    ]


async def test_a_part_gets_no_lock_while_it_moves() -> None:
    run = _factory()
    factory = FakeFactory(run)
    place = factory.places["waiting-1"]
    factory.put(place.x - 0.03, place.y, place.z)

    def slide() -> None:
        x = min(place.x, factory.pose.x + 0.001)
        factory.pose = replace(factory.pose, x=x)

    factory.on_step = slide
    locks = PartLocks(run.parts, grippers_of(run, factory, factory), stands_of(run), factory)

    assert await factory.finish(locks.lock_all(1.0)) == []

    assert factory.pose.x == pytest.approx(place.x)


async def test_a_part_that_stands_above_the_surface_of_its_place_gets_no_lock(
    caplog: pytest.LogCaptureFixture,
) -> None:
    run = _factory()
    factory = FakeFactory(run)
    factory.box_below = factory.places["waiting-1"].z + 0.01
    factory.put(factory.pose.x, factory.pose.y, factory.box_below)
    locks = PartLocks(run.parts, grippers_of(run, factory, factory), stands_of(run), factory)

    assert await factory.finish(locks.lock_all(1.0)) == ["B1"]

    assert factory.changes == []
    [error] = _errors(caplog)
    assert "waiting-1, 10.0 mm" in error


async def test_a_part_that_the_arm_drops_on_its_way_gets_no_lock(
    cell: Cell, caplog: pytest.LogCaptureFixture
) -> None:
    factory = cell.factory
    way = [factory.places[name] for name in ("waiting-1", "inspection-1")]

    def open_between_the_places() -> None:
        distance = min(math.dist((factory.pose.x, factory.pose.y), (p.x, p.y)) for p in way)
        if distance > 0.3 and factory.force.force > 0:
            factory.command_fingers(ARM, -10.0)

    factory.on_step = open_between_the_places

    failure = await cell.move("waiting-1", "inspection-1")

    assert failure is not None
    assert failure.kind is FailureKind.PART_LOST
    assert factory.changes[-1] == ("open", ARM)
    assert cell.locks.holder_of("B1") is None
    assert factory.pose.z == pytest.approx(0.04)
    [error] = _errors(caplog)
    assert error.startswith("The part B1 stands still, but is in no place: ")


async def test_the_part_drives_with_the_vehicle(cell: Cell) -> None:
    factory = cell.factory
    assert await cell.move("waiting-1", "inspection-dock-1") is None
    assert cell.locks.holder_of("B1") == VEHICLE
    assert factory.changes[-1] == ("close", VEHICLE)
    on_tray = factory.pose.x - factory.vehicle.x, factory.pose.y - factory.vehicle.y

    def drive() -> None:
        pose = factory.vehicle
        factory.vehicle = VehiclePose(pose.x, pose.y - 0.01, pose.turn)

    factory.on_step = drive
    await factory.run_for(1.0)

    assert cell.locks.holder_of("B1") == VEHICLE
    assert factory.changes[-1] == ("close", VEHICLE)
    assert (
        factory.pose.x - factory.vehicle.x,
        factory.pose.y - factory.vehicle.y,
    ) == pytest.approx(on_tray)


async def test_the_fork_takes_the_lock_when_it_lifts_the_part(cell: Cell) -> None:
    factory = cell.factory
    assert await cell.move("waiting-1", "storage-in") is None
    assert cell.locks.holder_of("B1") == "storage-in"
    origin, target = factory.places["storage-in"], factory.places["storage-2-1"]
    changes = len(factory.changes)

    start, end = cell.fork_at(origin), cell.fork_at(target)
    await cell.move_fork(along=start["along"], height=origin.z - 0.012)
    await cell.move_fork(reach=start["reach"])
    # The fork is below the part and does not touch it.
    assert cell.locks.holder_of("B1") == "storage-in"
    await cell.move_fork(0.4, height=origin.z + 0.015)
    assert cell.locks.holder_of("B1") == FORK
    await cell.move_fork(reach=0.0)
    await cell.move_fork(along=end["along"], height=target.z + 0.015)
    await cell.move_fork(reach=end["reach"])
    assert cell.locks.holder_of("B1") == FORK
    await cell.move_fork(0.4, height=target.z - 0.012)
    await cell.move_fork(reach=0.0)

    assert cell.locks.holder_of("B1") == "storage-2-1"
    rack = "storage-robot-1-rack"
    assert factory.changes[changes:] == [
        ("open", rack),
        ("close", FORK),
        ("open", FORK),
        ("close", rack),
    ]
    assert (factory.pose.x, factory.pose.y) == pytest.approx((target.x, target.y))
    assert factory.pose.z == pytest.approx(target.z + 0.04)


async def test_a_fork_far_from_the_center_of_a_part_does_not_take_it(
    cell: Cell, caplog: pytest.LogCaptureFixture
) -> None:
    factory = cell.factory
    assert await cell.move("waiting-1", "storage-in") is None
    start = cell.fork_at(factory.places["storage-in"])
    changes = list(factory.changes)

    await cell.move_fork(along=start["along"] + 0.025, height=0.45 - 0.012)
    await cell.move_fork(reach=start["reach"])
    await cell.move_fork(0.4, height=0.45 + 0.004)

    assert cell.locks.holder_of("B1") == "storage-in"
    assert factory.changes == changes
    [error] = _errors(caplog)
    assert "is too far from the middle: storage-robot-1, 25.0 mm" in error


async def test_a_fork_that_stops_in_the_middle_of_a_lift_is_an_error(
    cell: Cell, caplog: pytest.LogCaptureFixture
) -> None:
    assert await cell.move("waiting-1", "storage-in") is None
    start = cell.fork_at(cell.factory.places["storage-in"])

    await cell.move_fork(along=start["along"], height=0.45 - 0.012)
    await cell.move_fork(reach=start["reach"])
    await cell.move_fork(0.4, height=0.45 + 0.002)
    assert _errors(caplog) == []
    await cell.factory.run_for(2.0)

    assert cell.locks.holder_of("B1") is None
    [error] = _errors(caplog)
    assert "has no lock, because a robot stopped below it or around it: storage-in, 2.0 mm" in error


async def test_a_lock_that_does_not_answer_is_an_error(
    cell: Cell, caplog: pytest.LogCaptureFixture
) -> None:
    factory = cell.factory
    factory.answers = False

    failure = await cell.move("waiting-1", "inspection-1")

    assert failure is not None
    assert cell.locks.holder_of("B1") is None
    assert [text for text in _errors(caplog) if "too long" in text] == [
        "The part B1 waits too long for its release: waiting-1, 0.0 mm from the correct position."
    ]


def test_each_object_that_can_get_a_part_has_a_link_for_its_lock() -> None:
    run = _factory()
    simulation = FakeFactory(run)
    holders = (*grippers_of(run, simulation, simulation), *stands_of(run))

    assert holder_links(run).keys() == {holder.model for holder in holders}
