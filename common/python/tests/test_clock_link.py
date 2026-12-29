"""The programs use api/clock/clock.proto correctly."""

import asyncio
from collections.abc import AsyncIterator

import grpc
import pytest
from estafet_api import clock_pb2, clock_pb2_grpc
from estafet_common import RunClock
from estafet_common.clock_link import OrderReports, follow_clock, open_channel
from estafet_common.mailbox import Mailbox


class FakeClock(clock_pb2_grpc.ClockServicer):
    """The clock of a world program with fixed times. It writes down each message."""

    def __init__(self) -> None:
        # The times that each connection gets.
        self.times = [[1.0], [2.0]]
        self.must_confirm = False
        self.messages: list[clock_pb2.MessageCount] = []
        self.connections = 0
        # The number of the connection that ends without a wait for the confirmation.
        self.lost_connection = 0
        self.all_confirmed = asyncio.Event()
        self.clock_messages: list[clock_pb2.FollowRequest] = []

    async def Follow(
        self, request_iterator: AsyncIterator[clock_pb2.FollowRequest], _context: object
    ) -> AsyncIterator[clock_pb2.FollowResponse]:
        self.clock_messages.append(await anext(request_iterator))
        self.connections += 1
        for time in self.times.pop(0):
            yield clock_pb2.FollowResponse(
                time=time, must_confirm=self.must_confirm, messages=self.messages
            )
            if self.connections == self.lost_connection:
                return
            if self.must_confirm:
                self.clock_messages.append(await anext(request_iterator))
        self.all_confirmed.set()

    async def ListSilentDevices(
        self, _request: clock_pb2.ListSilentDevicesRequest, _context: object
    ) -> clock_pb2.ListSilentDevicesResponse:
        return clock_pb2.ListSilentDevicesResponse()


@pytest.fixture
def world() -> FakeClock:
    return FakeClock()


@pytest.fixture
async def channel(world: FakeClock) -> AsyncIterator[grpc.aio.Channel]:
    server = grpc.aio.server()
    clock_pb2_grpc.add_ClockServicer_to_server(world, server)
    port = server.add_insecure_port("127.0.0.1:0")
    await server.start()
    async with open_channel(f"127.0.0.1:{port}") as channel:
        yield channel
    await server.stop(None)


async def test_the_clock_continues_after_the_connection_stops(channel: grpc.aio.Channel) -> None:
    clock = RunClock()
    following = asyncio.create_task(follow_clock(channel, "device-1", clock, lambda: None))

    async with asyncio.timeout(5):
        await clock.wait_until(2.0)

    following.cancel()
    assert clock.now == 2.0


async def test_a_program_confirms_a_time_when_its_work_ended(
    world: FakeClock, channel: grpc.aio.Channel
) -> None:
    world.times = [[1.0, 1.5]]
    world.must_confirm = True
    clock = RunClock()
    reports = iter([OrderReports(7, 3), None])
    hold = clock.hold()
    following = asyncio.create_task(follow_clock(channel, "device-1", clock, lambda: next(reports)))
    async with asyncio.timeout(5):
        await clock.wait_until(1.0)
        await asyncio.sleep(0.05)
        assert clock.now == 1.0

        hold.release()

        await clock.wait_until(1.5)
        await world.all_confirmed.wait()
    following.cancel()

    assert world.clock_messages == [
        clock_pb2.FollowRequest(join=clock_pb2.Join(program="device-1")),
        clock_pb2.FollowRequest(
            confirmation=clock_pb2.Confirmation(
                worked=True, reports=[clock_pb2.OrderReports(order=7, count=3)]
            )
        ),
        clock_pb2.FollowRequest(confirmation=clock_pb2.Confirmation(worked=False)),
    ]


async def test_work_does_not_stop_a_clock_that_needs_no_confirmation(
    world: FakeClock, channel: grpc.aio.Channel
) -> None:
    world.times = [[1.0, 1.5]]
    clock = RunClock()
    with clock.hold():
        following = asyncio.create_task(follow_clock(channel, "device-1", clock, lambda: None))
        async with asyncio.timeout(5):
            await clock.wait_until(1.5)
    following.cancel()


async def test_a_program_confirms_its_work_again_after_a_lost_connection(
    world: FakeClock, channel: grpc.aio.Channel
) -> None:
    world.times = [[1.0], [1.0, 1.5]]
    world.must_confirm = True
    world.lost_connection = 1
    clock = RunClock()
    reports = iter([OrderReports(7, 3)])
    hold = clock.hold()
    following = asyncio.create_task(
        follow_clock(channel, "device-1", clock, lambda: next(reports, None))
    )
    async with asyncio.timeout(5):
        await clock.wait_until(1.0)
        # The connection ends while the arm works.
        await asyncio.sleep(0.05)
        hold.release()
        await world.all_confirmed.wait()
    following.cancel()

    join = clock_pb2.FollowRequest(join=clock_pb2.Join(program="device-1"))
    assert world.clock_messages == [
        join,
        join,
        clock_pb2.FollowRequest(
            confirmation=clock_pb2.Confirmation(
                worked=True, reports=[clock_pb2.OrderReports(order=7, count=3)]
            )
        ),
        clock_pb2.FollowRequest(confirmation=clock_pb2.Confirmation(worked=False)),
    ]


async def test_a_program_confirms_a_time_when_it_has_all_messages_for_it(
    world: FakeClock, channel: grpc.aio.Channel
) -> None:
    world.times = [[1.0]]
    world.must_confirm = True
    world.messages = [clock_pb2.MessageCount(program="fleet-1", count=2)]
    clock = RunClock()
    mailbox = Mailbox()
    mailbox.count_received("fleet-1")
    following = asyncio.create_task(follow_clock(channel, "device-1", clock, mailbox=mailbox))
    async with asyncio.timeout(5):
        await clock.wait_until(1.0)
        await asyncio.sleep(0.05)
        assert len(world.clock_messages) == 1

        with clock.hold():
            mailbox.count_received("fleet-1")
            # The work of the message sends an answer.
            mailbox.count_sent("fleet-1")
        await world.all_confirmed.wait()
    following.cancel()

    assert world.clock_messages[1] == clock_pb2.FollowRequest(
        confirmation=clock_pb2.Confirmation(
            worked=True, messages=[clock_pb2.MessageCount(program="fleet-1", count=1)]
        )
    )
