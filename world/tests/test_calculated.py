"""The link of the device programs to the calculated world, on a real connection."""

from collections.abc import AsyncIterator, Awaitable
from dataclasses import replace
from pathlib import Path

import grpc
import pytest
from estafet_api import world_pb2, world_pb2_grpc
from estafet_common.problems_file import Problem
from estafet_common.run_file import RunFile, read_run_file
from estafet_world.calculated import CalculatedWorld
from estafet_world.delays import DelayKind, Delays
from estafet_world.machines import Machines
from estafet_world.processes import Processes
from estafet_world.refusals import PlaceIsFull
from estafet_world.service import CalculatedMovesService, WorldLinkService

EXAMPLE = Path(__file__).parents[2] / "api/run-file/example.json"
PROBLEMS = (
    Problem("B1", 1, extra_seconds=300, rejected=False),
    Problem("B1", 3, extra_seconds=0, rejected=True),
)


class FakeClock:
    """The time of the run, which the test changes."""

    now = 0.0


@pytest.fixture
def clock() -> FakeClock:
    return FakeClock()


@pytest.fixture
def delays(clock: FakeClock) -> Delays:
    return Delays({"inspection-1": DelayKind("slow", 180.0)}, lambda: clock.now)


@pytest.fixture
async def channel(delays: Delays) -> AsyncIterator[grpc.aio.Channel]:
    run = read_run_file(EXAMPLE)
    assert isinstance(run, RunFile)
    world = CalculatedWorld(run)
    server = grpc.aio.server()
    processes = Processes(["inspection-1"], world, PROBLEMS)
    machines = Machines(["inspection-1"], lambda _machine, _state: None)
    world_pb2_grpc.add_WorldLinkServicer_to_server(
        WorldLinkService(world, processes, machines, delays), server
    )
    world_pb2_grpc.add_CalculatedMovesServicer_to_server(CalculatedMovesService(world), server)
    port = server.add_insecure_port("127.0.0.1:0")
    await server.start()
    async with grpc.aio.insecure_channel(f"127.0.0.1:{port}") as channel:
        yield channel
    await server.stop(None)


@pytest.fixture
def link(channel: grpc.aio.Channel) -> world_pb2_grpc.WorldLinkAsyncStub:
    return world_pb2_grpc.WorldLinkStub(channel)


@pytest.fixture
def moves(channel: grpc.aio.Channel) -> world_pb2_grpc.CalculatedMovesAsyncStub:
    return world_pb2_grpc.CalculatedMovesStub(channel)


async def _part_in(link: world_pb2_grpc.WorldLinkAsyncStub, place: str) -> str:
    return (await link.GetPlace(world_pb2.GetPlaceRequest(place=place))).part


async def _put(moves: world_pb2_grpc.CalculatedMovesAsyncStub, part: str, place: str) -> None:
    await moves.PutPart(world_pb2.PutPartRequest(part=part, place=place))


async def _code(call: Awaitable[object]) -> grpc.StatusCode:
    with pytest.raises(grpc.aio.AioRpcError) as error:
        await call
    return error.value.code()


async def test_a_part_starts_in_the_place_of_the_run_file(
    link: world_pb2_grpc.WorldLinkAsyncStub,
) -> None:
    assert await _part_in(link, "waiting-1") == "B1"
    assert await _part_in(link, "waiting-2") == ""


async def test_a_part_is_in_one_place_only(
    link: world_pb2_grpc.WorldLinkAsyncStub, moves: world_pb2_grpc.CalculatedMovesAsyncStub
) -> None:
    await _put(moves, "B1", "inspection-1")

    assert await _part_in(link, "inspection-1") == "B1"
    assert await _part_in(link, "waiting-1") == ""


async def test_a_part_can_go_back_and_leaves_no_copy(
    link: world_pb2_grpc.WorldLinkAsyncStub, moves: world_pb2_grpc.CalculatedMovesAsyncStub
) -> None:
    for place in ("inspection-1", "waiting-2", "waiting-2"):
        await _put(moves, "B1", place)

    parts = [await _part_in(link, place) for place in ("waiting-1", "inspection-1", "waiting-2")]
    assert parts == ["", "", "B1"]


async def test_unknown_names_are_not_found(
    link: world_pb2_grpc.WorldLinkAsyncStub, moves: world_pb2_grpc.CalculatedMovesAsyncStub
) -> None:
    assert await _code(_put(moves, "X9", "waiting-2")) is grpc.StatusCode.NOT_FOUND
    assert await _code(_put(moves, "B1", "moon")) is grpc.StatusCode.NOT_FOUND
    assert await _code(_part_in(link, "moon")) is grpc.StatusCode.NOT_FOUND
    # A place that is not a machine cannot process a part.
    assert await _code(_start(link, "waiting-1", 1)) is grpc.StatusCode.NOT_FOUND


async def test_a_machine_without_a_part_cannot_start(
    link: world_pb2_grpc.WorldLinkAsyncStub,
) -> None:
    assert await _code(_start(link, "inspection-1", 1)) is grpc.StatusCode.FAILED_PRECONDITION


async def test_each_step_of_a_part_has_the_planned_problem(
    link: world_pb2_grpc.WorldLinkAsyncStub,
    moves: world_pb2_grpc.CalculatedMovesAsyncStub,
) -> None:
    await _put(moves, "B1", "inspection-1")

    steps = [await _start(link, "inspection-1", order) for order in range(1, 5)]

    assert steps == [(300.0, False), (0.0, False), (0.0, True), (0.0, False)]


async def test_the_same_order_again_is_no_new_step(
    link: world_pb2_grpc.WorldLinkAsyncStub,
    moves: world_pb2_grpc.CalculatedMovesAsyncStub,
) -> None:
    await _put(moves, "B1", "inspection-1")

    steps = [await _start(link, "inspection-1", order) for order in (7, 7, 8, 9)]

    assert steps == [(300.0, False), (300.0, False), (0.0, False), (0.0, True)]


async def _start(
    link: world_pb2_grpc.WorldLinkAsyncStub, machine: str, order: int
) -> tuple[float, bool]:
    request = world_pb2.StartProcessRequest(machine=machine, order=order)
    response = await link.StartProcess(request)
    return response.extra_seconds, response.rejected


async def test_a_device_reads_how_much_longer_its_work_takes(
    link: world_pb2_grpc.WorldLinkAsyncStub, delays: Delays, clock: FakeClock
) -> None:
    async def delay() -> float:
        request = world_pb2.GetDelayRequest(device="inspection-1")
        return (await link.GetDelay(request)).seconds

    assert await delay() == 0
    delays.add("inspection-1")
    assert await delay() == 180
    clock.now = 100.0
    assert await delay() == 80
    clock.now = 180.0
    assert await delay() == 0


async def test_an_unknown_device_has_no_delay(link: world_pb2_grpc.WorldLinkAsyncStub) -> None:
    call = link.GetDelay(world_pb2.GetDelayRequest(device="moon"))

    assert await _code(call) is grpc.StatusCode.NOT_FOUND


async def test_a_vehicle_that_drives_is_a_place() -> None:
    run = read_run_file(EXAMPLE.with_name("example-with-vehicles.json"))
    assert isinstance(run, RunFile)
    world = CalculatedWorld(run)

    assert world.put_part("B1", "inspection-dock-2") is None
    assert world.put_part("B1", "vehicle-2") is None

    assert world.part_in_place("inspection-dock-2") is None
    assert world.part_in_place("vehicle-2") == "B1"


async def test_a_place_can_have_only_one_part() -> None:
    run = read_run_file(EXAMPLE)
    assert isinstance(run, RunFile)
    second = replace(run.parts[0], name="B2", start="waiting-2")
    world = CalculatedWorld(replace(run, parts=(*run.parts, second)))

    assert world.put_part("B1", "waiting-2") == PlaceIsFull("waiting-2", "B2")

    assert world.part_in_place("waiting-1") == "B1"
    assert world.part_in_place("waiting-2") == "B2"
