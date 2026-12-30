"""The CNC program uses api/world/world.proto correctly."""

import asyncio
from collections.abc import AsyncIterator
from contextlib import asynccontextmanager, suppress

import grpc
import pytest
from estafet_api import world_pb2, world_pb2_grpc
from estafet_common.clock_link import open_channel
from estafet_frasmark_m5.jobs import Job, JobOrder, State, Unavailable
from estafet_frasmark_m5.world_link import GrpcPartPlace, GrpcStateDisplay


class FakeWorld(world_pb2_grpc.WorldLinkServicer):
    """A world program with a part in the machine cnc-1."""

    def __init__(self) -> None:
        self.answers = asyncio.Event()
        self.answers.set()
        self.states: asyncio.Queue[tuple[str, int]] = asyncio.Queue()
        self.loses_the_connection = asyncio.Event()

    async def GetPlace(
        self, request: world_pb2.GetPlaceRequest, _context: object
    ) -> world_pb2.GetPlaceResponse:
        await self.answers.wait()
        return world_pb2.GetPlaceResponse(part="B1" if request.place == "cnc-1" else "")

    async def StartProcess(
        self,
        request: world_pb2.StartProcessRequest,
        context: grpc.aio.ServicerContext[
            world_pb2.StartProcessRequest, world_pb2.StartProcessResponse
        ],
    ) -> world_pb2.StartProcessResponse:
        if request.machine != "cnc-1":
            await context.abort(grpc.StatusCode.FAILED_PRECONDITION, "The machine has no part.")
        return world_pb2.StartProcessResponse(extra_seconds=60.0 if request.order == 7 else 0.0)

    async def GetDelay(
        self, request: world_pb2.GetDelayRequest, _context: object
    ) -> world_pb2.GetDelayResponse:
        await self.answers.wait()
        return world_pb2.GetDelayResponse(seconds=180.0 if request.device == "cnc-1" else 0.0)

    async def ShowMachineState(
        self,
        request_iterator: AsyncIterator[world_pb2.ShowMachineStateRequest],
        context: grpc.aio.ServicerContext[
            world_pb2.ShowMachineStateRequest, world_pb2.ShowMachineStateResponse
        ],
    ) -> world_pb2.ShowMachineStateResponse:
        async for request in request_iterator:
            self.states.put_nowait((request.machine, request.state))
            if self.loses_the_connection.is_set():
                self.loses_the_connection.clear()
                await context.abort(grpc.StatusCode.UNAVAILABLE, "The connection is lost.")
        return world_pb2.ShowMachineStateResponse()

    async def PutPart(self, _request: object, _context: object) -> world_pb2.PutPartResponse:
        # A machine does not move a part.
        raise NotImplementedError


@pytest.fixture
def world() -> FakeWorld:
    return FakeWorld()


async def _start(world: FakeWorld, port: int) -> tuple[grpc.aio.Server, int]:
    """Start the world program. Port 0 is a free port of the computer."""
    server = grpc.aio.server()
    world_pb2_grpc.add_WorldLinkServicer_to_server(world, server)
    port = server.add_insecure_port(f"127.0.0.1:{port}")
    await server.start()
    return server, port


@pytest.fixture
async def channel(world: FakeWorld) -> AsyncIterator[grpc.aio.Channel]:
    server, port = await _start(world, 0)
    async with open_channel(f"127.0.0.1:{port}") as channel:
        yield channel
    await server.stop(None)


async def test_the_machine_knows_the_part_in_its_own_place(channel: grpc.aio.Channel) -> None:
    assert await GrpcPartPlace(channel, "cnc-1").part() == "B1"
    assert await GrpcPartPlace(channel, "cnc-2").part() == ""


async def test_the_world_says_how_late_a_step_is(channel: grpc.aio.Channel) -> None:
    place = GrpcPartPlace(channel, "cnc-1")

    assert await place.start_step(7) == 60.0
    assert await place.start_step(8) == 0.0


async def test_the_world_says_how_much_longer_the_work_takes(channel: grpc.aio.Channel) -> None:
    assert await GrpcPartPlace(channel, "cnc-1").delay_seconds() == 180.0
    assert await GrpcPartPlace(channel, "cnc-2").delay_seconds() == 0.0


async def test_a_refused_step_has_the_reason_of_the_world(channel: grpc.aio.Channel) -> None:
    assert await GrpcPartPlace(channel, "cnc-2").start_step(7) == Unavailable(
        "The world program did not answer: The machine has no part."
    )


async def test_a_world_that_does_not_answer_is_away(
    channel: grpc.aio.Channel, world: FakeWorld
) -> None:
    world.answers.clear()

    place = GrpcPartPlace(channel, "cnc-1", 0.05)
    assert isinstance(await place.part(), Unavailable)
    assert isinstance(await place.delay_seconds(), Unavailable)


@asynccontextmanager
async def _running(display: GrpcStateDisplay) -> AsyncIterator[None]:
    running = asyncio.create_task(display.run())
    yield
    running.cancel()
    with suppress(asyncio.CancelledError):
        await running


@pytest.fixture
async def display(channel: grpc.aio.Channel) -> AsyncIterator[GrpcStateDisplay]:
    display = GrpcStateDisplay(channel, "cnc-1")
    async with _running(display):
        yield display


async def _next_state(world: FakeWorld) -> int:
    async with asyncio.timeout(5):
        machine, state = await world.states.get()
    assert machine == "cnc-1"
    return state


async def test_the_machine_shows_that_it_waits_works_and_has_an_error(
    world: FakeWorld, display: GrpcStateDisplay
) -> None:
    job = JobOrder(7, "B1", 1)
    assert await _next_state(world) == world_pb2.MACHINE_STATE_WAITS

    for state, shown in (
        (State.ACCEPTED, world_pb2.MACHINE_STATE_WORKS),
        (State.RUNNING, world_pb2.MACHINE_STATE_WORKS),
        (State.DONE, world_pb2.MACHINE_STATE_WAITS),
        (State.FAILED, world_pb2.MACHINE_STATE_ERROR),
    ):
        display.show(Job(job, state, 5.0))
        assert await _next_state(world) == shown


async def test_the_machine_shows_its_last_state_again_after_a_lost_connection(
    world: FakeWorld, display: GrpcStateDisplay
) -> None:
    await _next_state(world)
    world.loses_the_connection.set()
    display.show(Job(JobOrder(7, "B1", 1), State.RUNNING, 5.0))
    assert await _next_state(world) == world_pb2.MACHINE_STATE_WORKS

    # The program connects again.
    assert await _next_state(world) == world_pb2.MACHINE_STATE_WORKS


async def test_the_machine_shows_the_same_state_again_and_again(
    world: FakeWorld, channel: grpc.aio.Channel
) -> None:
    async with _running(GrpcStateDisplay(channel, "cnc-1", repeat_seconds=0.02)):
        for _ in range(3):
            assert await _next_state(world) == world_pb2.MACHINE_STATE_WAITS


async def test_the_machine_shows_a_state_that_changed_while_the_world_was_away(
    world: FakeWorld,
) -> None:
    server, port = await _start(world, 0)
    async with open_channel(f"127.0.0.1:{port}") as channel:
        display = GrpcStateDisplay(channel, "cnc-1", repeat_seconds=60)
        async with _running(display):
            await _next_state(world)
            await server.stop(None)
            # The machine tries to connect again before its state changes.
            await asyncio.sleep(1.5)
            display.show(Job(JobOrder(7, "B1", 1), State.RUNNING, 5.0))

            server, _ = await _start(world, port)

            while await _next_state(world) != world_pb2.MACHINE_STATE_WORKS:
                pass
    await server.stop(None)
