import asyncio
import itertools
from collections.abc import AsyncIterator
from pathlib import Path

import grpc
import pytest
from estafet_api import clock_pb2, clock_pb2_grpc, world_pb2, world_pb2_grpc
from estafet_common import RunClock
from estafet_common.arm_kinematics import REST_JOINTS, Joints
from estafet_common.problems_file import Problem
from estafet_common.run_file import RunFile, read_run_file
from estafet_world.processes import Processes
from estafet_world.service import ArmHardwareService, ClockService, WorldLinkService
from estafet_world.simulation import PartPose
from estafet_world.world import World

EXAMPLE = Path(__file__).parents[2] / "api/run-file/example.json"
TARGET: Joints = (1.0, 0.5, 1.5, 0.2, -1.0)


class FakeSimulation:
    """Joints that follow their target at once, and parts that stay where the test puts them."""

    def __init__(self) -> None:
        self.clock = RunClock()
        self.commands: list[Joints] = [REST_JOINTS]
        self.force = 0.0
        self.pose = PartPose(3.925, 0.55, 0.45 + 0.04, 1.5)

    def command_joints(self, arm: str, joints: Joints) -> None:
        assert arm == "arm-2"
        self.commands.append(joints)

    def joints(self, arm: str) -> Joints:
        assert arm == "arm-2"
        return self.commands[-1]

    def command_fingers(self, arm: str, force: float) -> None:
        assert arm == "arm-2"
        self.force = force

    def part_pose(self, part: str) -> PartPose:
        assert part == "B1"
        return self.pose

    async def run(self, seconds: float) -> None:
        """Let the simulation continue in steps of 0.01 seconds."""
        for _ in range(round(seconds / 0.01)):
            self.clock.advance_to(self.clock.now + 0.0101)
            await asyncio.sleep(0)
            await asyncio.sleep(0)


@pytest.fixture
def simulation() -> FakeSimulation:
    return FakeSimulation()


@pytest.fixture
async def channel(simulation: FakeSimulation) -> AsyncIterator[grpc.aio.Channel]:
    run = read_run_file(EXAMPLE)
    assert isinstance(run, RunFile)
    server = grpc.aio.server()
    clock_pb2_grpc.add_ClockServicer_to_server(ClockService(simulation.clock, ["arm-2"]), server)
    world = World(run, simulation)
    processes = Processes(["inspection-1"], world, [Problem("B1", 1, 12.5, rejected=False)])
    world_pb2_grpc.add_WorldLinkServicer_to_server(WorldLinkService(world, processes), server)
    world_pb2_grpc.add_ArmHardwareServicer_to_server(ArmHardwareService(world), server)
    port = server.add_insecure_port("127.0.0.1:0")
    await server.start()
    async with grpc.aio.insecure_channel(f"127.0.0.1:{port}") as channel:
        yield channel
    await server.stop(None)


@pytest.fixture
def link(channel: grpc.aio.Channel) -> world_pb2_grpc.WorldLinkAsyncStub:
    return world_pb2_grpc.WorldLinkStub(channel)


@pytest.fixture
def arms(channel: grpc.aio.Channel) -> world_pb2_grpc.ArmHardwareAsyncStub:
    return world_pb2_grpc.ArmHardwareStub(channel)


def _move(duration: float = 2.0, arm: str = "arm-2") -> world_pb2.MoveJointsRequest:
    return world_pb2.MoveJointsRequest(arm=arm, positions=TARGET, duration=duration)


async def _finish[T](simulation: FakeSimulation, work: asyncio.Future[T]) -> T:
    """Move the clock until the work is done."""
    while not work.done():
        await simulation.run(0.1)
        await asyncio.sleep(0.001)
    return work.result()


async def test_an_arm_moves_smoothly_to_its_target(simulation: FakeSimulation) -> None:
    run = read_run_file(EXAMPLE)
    assert isinstance(run, RunFile)
    world = World(run, simulation)

    result = await _finish(
        simulation, asyncio.ensure_future(world.move_joints("arm-2", TARGET, 2.0))
    )

    assert result == pytest.approx(TARGET)
    assert 1.99 < simulation.clock.now < 2.2
    yaw = [joints[0] for joints in simulation.commands]
    steps = [b - a for a, b in itertools.pairwise(yaw)]
    assert all(step >= 0 for step in steps)
    # The movement starts and ends slowly, and it is fast in the middle.
    assert steps[0] < 0.001
    assert steps[-1] < 0.001
    assert max(steps) == pytest.approx(steps[len(steps) // 2], rel=0.05)


async def test_an_arm_does_one_movement_at_a_time(
    simulation: FakeSimulation, arms: world_pb2_grpc.ArmHardwareAsyncStub
) -> None:
    first = asyncio.ensure_future(_call(arms.MoveJoints(_move())))
    while not simulation.clock.now:
        await asyncio.sleep(0.01)
        await simulation.run(0.01)

    with pytest.raises(grpc.aio.AioRpcError) as error:
        await arms.MoveJoints(_move())

    assert error.value.code() is grpc.StatusCode.FAILED_PRECONDITION
    assert (await _finish(simulation, first)).positions == pytest.approx(TARGET)
    # The arm is free again.
    second = asyncio.ensure_future(_call(arms.MoveJoints(_move())))
    assert (await _finish(simulation, second)).positions == pytest.approx(TARGET)


async def _call[Request, Response](
    call: grpc.aio.UnaryUnaryCall[Request, Response],
) -> Response:
    return await call


@pytest.mark.parametrize(
    ("request_", "code"),
    [
        (_move(arm="arm-9"), grpc.StatusCode.NOT_FOUND),
        (_move(duration=0.0), grpc.StatusCode.INVALID_ARGUMENT),
        (_move(duration=float("nan")), grpc.StatusCode.INVALID_ARGUMENT),
        (
            world_pb2.MoveJointsRequest(arm="arm-2", positions=[1.0], duration=1.0),
            grpc.StatusCode.INVALID_ARGUMENT,
        ),
        (
            world_pb2.MoveJointsRequest(
                arm="arm-2", positions=[0.0, 0.0, 0.0, 0.0, float("inf")], duration=1.0
            ),
            grpc.StatusCode.INVALID_ARGUMENT,
        ),
    ],
)
async def test_a_movement_that_is_not_valid_does_not_start(
    simulation: FakeSimulation,
    arms: world_pb2_grpc.ArmHardwareAsyncStub,
    request_: world_pb2.MoveJointsRequest,
    code: grpc.StatusCode,
) -> None:
    with pytest.raises(grpc.aio.AioRpcError) as error:
        await arms.MoveJoints(request_)

    assert error.value.code() is code
    assert simulation.commands == [REST_JOINTS]


async def test_the_fingers_get_the_force(
    simulation: FakeSimulation, arms: world_pb2_grpc.ArmHardwareAsyncStub
) -> None:
    await arms.SetFingerForce(world_pb2.SetFingerForceRequest(arm="arm-2", force=60.0))

    assert simulation.force == 60.0


async def test_a_force_must_be_a_number_and_the_arm_must_exist(
    arms: world_pb2_grpc.ArmHardwareAsyncStub,
) -> None:
    for arm, force, code in (
        ("arm-2", float("nan"), grpc.StatusCode.INVALID_ARGUMENT),
        ("arm-9", 60.0, grpc.StatusCode.NOT_FOUND),
    ):
        with pytest.raises(grpc.aio.AioRpcError) as error:
            await arms.SetFingerForce(world_pb2.SetFingerForceRequest(arm=arm, force=force))
        assert error.value.code() is code


async def test_the_real_position_of_a_part_can_be_read(
    arms: world_pb2_grpc.ArmHardwareAsyncStub,
) -> None:
    part = await arms.GetPart(world_pb2.GetPartRequest(part="B1"))

    assert (part.x, part.y, part.z) == pytest.approx((3.925, 0.55, 0.49))
    assert (part.turn, part.height) == pytest.approx((1.5, 0.08))


@pytest.mark.parametrize(
    ("pose", "place", "part"),
    [
        (PartPose(3.93, 0.56, 0.49, 0.0), "waiting-1", "B1"),
        (PartPose(3.93, 0.56, 0.49, 0.0), "waiting-2", ""),
        # The part is above the place, in the fingers of the arm.
        (PartPose(3.925, 0.55, 0.60, 0.0), "waiting-1", ""),
        # The part fell on the floor below the place.
        (PartPose(3.925, 0.55, 0.04, 0.0), "waiting-1", ""),
        (PartPose(3.99, 0.55, 0.49, 0.0), "waiting-1", ""),
    ],
)
async def test_a_part_is_in_a_place_when_it_stands_there(
    simulation: FakeSimulation,
    link: world_pb2_grpc.WorldLinkAsyncStub,
    pose: PartPose,
    place: str,
    part: str,
) -> None:
    simulation.pose = pose

    response = await link.GetPlace(world_pb2.GetPlaceRequest(place=place))

    assert response.part == part


async def test_unknown_parts_and_places_are_not_found(
    link: world_pb2_grpc.WorldLinkAsyncStub,
    arms: world_pb2_grpc.ArmHardwareAsyncStub,
) -> None:
    with pytest.raises(grpc.aio.AioRpcError) as part_error:
        await arms.GetPart(world_pb2.GetPartRequest(part="X9"))
    with pytest.raises(grpc.aio.AioRpcError) as place_error:
        await link.GetPlace(world_pb2.GetPlaceRequest(place="moon"))

    assert part_error.value.code() is grpc.StatusCode.NOT_FOUND
    assert place_error.value.code() is grpc.StatusCode.NOT_FOUND


async def test_a_step_starts_only_when_the_part_stands_in_the_machine(
    simulation: FakeSimulation, link: world_pb2_grpc.WorldLinkAsyncStub
) -> None:
    request = world_pb2.StartProcessRequest(machine="inspection-1")
    with pytest.raises(grpc.aio.AioRpcError) as error:
        await link.StartProcess(request)
    assert error.value.code() is grpc.StatusCode.FAILED_PRECONDITION
    simulation.pose = PartPose(4.7, 0.0, 0.49, 0.0)

    response = await link.StartProcess(request)

    assert response.extra_seconds == 12.5


async def test_the_clock_sends_the_time_now_and_then_each_tenth_of_a_second(
    simulation: FakeSimulation, channel: grpc.aio.Channel
) -> None:
    simulation.clock.advance_to(5.0)
    clock: clock_pb2_grpc.ClockAsyncStub = clock_pb2_grpc.ClockStub(channel)
    call = clock.Follow()
    await call.write(clock_pb2.FollowRequest(join=clock_pb2.Join(program="arm-2")))
    times = aiter(call)

    first = await anext(times)
    assert first.time == 5.0
    # The 3D world does not wait for the programs.
    assert not first.must_confirm
    simulation.clock.advance_to(5.05)
    following = asyncio.ensure_future(anext(times))
    simulation.clock.advance_to(5.11)

    assert (await following).time == 5.11


async def test_a_program_that_is_not_in_the_run_gets_no_time(channel: grpc.aio.Channel) -> None:
    clock: clock_pb2_grpc.ClockAsyncStub = clock_pb2_grpc.ClockStub(channel)
    call = clock.Follow()
    await call.write(clock_pb2.FollowRequest(join=clock_pb2.Join(program="arm-9")))

    async with asyncio.timeout(5):
        assert await call.code() is grpc.StatusCode.NOT_FOUND
