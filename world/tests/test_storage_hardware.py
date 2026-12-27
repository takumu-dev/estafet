"""The link of the storage robot program to the 3D world, on a real connection."""

import asyncio
import itertools
from collections.abc import AsyncIterator, Coroutine
from pathlib import Path

import grpc
import pytest
from estafet_api import world_pb2, world_pb2_grpc
from estafet_common import RunClock
from estafet_common.run_file import RunFile, read_run_file
from estafet_common.storage_axes import START_POSITIONS, AxisPositions
from estafet_world.service import StorageHardwareService
from estafet_world.storage_hardware import StorageHardware

EXAMPLE = Path(__file__).parents[2] / "api/run-file/example-with-storage.json"
ROBOT = "storage-robot-1"
TARGET = AxisPositions(along=0.16, height=0.3, reach=-0.22)


class FakeAxes:
    """Axes that stay a little behind their target."""

    def __init__(self) -> None:
        self.clock = RunClock()
        self.commands: list[AxisPositions] = [START_POSITIONS]

    def command_axes(self, robot: str, positions: AxisPositions) -> None:
        assert robot == ROBOT
        self.commands.append(positions)

    def axes(self, robot: str) -> AxisPositions:
        assert robot == ROBOT
        return self.commands[-1]._replace(reach=self.commands[-1].reach - 0.001)

    async def finish[T](self, work: Coroutine[None, None, T]) -> T:
        """Move the clock until the work is done."""
        task = asyncio.ensure_future(work)
        while not task.done():
            self.clock.advance_to(self.clock.now + 0.0101)
            await asyncio.sleep(0.0002)
        return task.result()


@pytest.fixture
def simulation() -> FakeAxes:
    return FakeAxes()


@pytest.fixture
async def robots(
    simulation: FakeAxes,
) -> AsyncIterator[world_pb2_grpc.StorageHardwareAsyncStub]:
    run = read_run_file(EXAMPLE)
    assert isinstance(run, RunFile)
    hardware = StorageHardware(run.storage_robots, simulation)
    server = grpc.aio.server()
    world_pb2_grpc.add_StorageHardwareServicer_to_server(StorageHardwareService(hardware), server)
    port = server.add_insecure_port("127.0.0.1:0")
    await server.start()
    async with grpc.aio.insecure_channel(f"127.0.0.1:{port}") as channel:
        yield world_pb2_grpc.StorageHardwareStub(channel)
    await server.stop(None)


def _request(
    *, robot: str = ROBOT, target: AxisPositions = TARGET, duration: float = 1.0
) -> world_pb2.MoveAxesRequest:
    return world_pb2.MoveAxesRequest(
        robot=robot, target=world_pb2.AxisPositions(**target._asdict()), duration=duration
    )


def _positions(message: world_pb2.AxisPositions) -> AxisPositions:
    return AxisPositions(message.along, message.height, message.reach)


async def _move(
    robots: world_pb2_grpc.StorageHardwareAsyncStub, request: world_pb2.MoveAxesRequest
) -> AxisPositions:
    return _positions((await robots.MoveAxes(request)).positions)


async def _code(call: Coroutine[None, None, object]) -> grpc.StatusCode:
    with pytest.raises(grpc.aio.AioRpcError) as error:
        await call
    return error.value.code()


async def test_the_program_reads_the_real_positions(
    robots: world_pb2_grpc.StorageHardwareAsyncStub,
) -> None:
    response = await robots.GetAxes(world_pb2.GetAxesRequest(robot=ROBOT))

    assert _positions(response.positions) == pytest.approx((0, START_POSITIONS.height, -0.001))


async def test_all_axes_move_smoothly_to_the_target(
    simulation: FakeAxes, robots: world_pb2_grpc.StorageHardwareAsyncStub
) -> None:
    end = await simulation.finish(_move(robots, _request()))

    # The answer has the real positions, and not the target.
    assert end == pytest.approx((0.16, 0.3, -0.221))
    assert simulation.commands[-1] == pytest.approx(TARGET)
    assert 0.99 < simulation.clock.now < 1.3
    for values in zip(*simulation.commands, strict=True):
        steps = [abs(b - a) for a, b in itertools.pairwise(values)]
        assert max(steps[0], steps[-1]) < 0.0005
        assert max(steps) > 0.002


async def test_a_movement_starts_where_the_last_one_ended(
    simulation: FakeAxes, robots: world_pb2_grpc.StorageHardwareAsyncStub
) -> None:
    await simulation.finish(_move(robots, _request()))
    before = len(simulation.commands)

    await simulation.finish(_move(robots, _request(target=TARGET._replace(reach=0.0))))

    assert simulation.commands[before] == pytest.approx(TARGET, abs=0.0005)


async def test_a_robot_does_one_movement_at_a_time(
    simulation: FakeAxes, robots: world_pb2_grpc.StorageHardwareAsyncStub
) -> None:
    first = asyncio.ensure_future(_move(robots, _request()))
    while len(simulation.commands) == 1:
        simulation.clock.advance_to(simulation.clock.now + 0.0101)
        await asyncio.sleep(0.001)

    assert await _code(_move(robots, _request())) is grpc.StatusCode.FAILED_PRECONDITION

    async def wait_for_first() -> None:
        await first

    await simulation.finish(wait_for_first())
    # The robot is free again.
    await simulation.finish(_move(robots, _request()))


@pytest.mark.parametrize(
    ("request_", "code"),
    [
        (_request(robot="arm-2"), grpc.StatusCode.NOT_FOUND),
        (_request(duration=0.05), grpc.StatusCode.INVALID_ARGUMENT),
        (_request(duration=float("nan")), grpc.StatusCode.INVALID_ARGUMENT),
        (_request(target=TARGET._replace(reach=float("inf"))), grpc.StatusCode.INVALID_ARGUMENT),
        (
            world_pb2.MoveAxesRequest(robot=ROBOT, duration=1.0),
            grpc.StatusCode.INVALID_ARGUMENT,
        ),
    ],
)
async def test_a_movement_that_is_not_valid_does_not_start(
    simulation: FakeAxes,
    robots: world_pb2_grpc.StorageHardwareAsyncStub,
    request_: world_pb2.MoveAxesRequest,
    code: grpc.StatusCode,
) -> None:
    assert await _code(_move(robots, request_)) is code
    assert simulation.commands == [START_POSITIONS]


async def test_the_positions_of_an_unknown_robot_are_not_found(
    robots: world_pb2_grpc.StorageHardwareAsyncStub,
) -> None:
    async def read() -> None:
        await robots.GetAxes(world_pb2.GetAxesRequest(robot="arm-2"))

    assert await _code(read()) is grpc.StatusCode.NOT_FOUND
