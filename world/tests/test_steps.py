"""The clock of the calculated world, on real connections."""

import asyncio
from collections.abc import AsyncIterator
from contextlib import asynccontextmanager
from dataclasses import dataclass, field

import grpc
import pytest
from estafet_api import clock_pb2, clock_pb2_grpc
from estafet_world.service import SteppedClockService
from estafet_world.steps import SteppedClock

type _Call = grpc.aio.StreamStreamCall[clock_pb2.FollowRequest, clock_pb2.FollowResponse]


@dataclass
class Program:
    """A program that the test controls."""

    call: _Call
    confirmed: list[float] = field(default_factory=list)

    async def next(self) -> clock_pb2.FollowResponse:
        async with asyncio.timeout(5):
            response = await self.call.read()
        assert isinstance(response, clock_pb2.FollowResponse), await self.call.details()
        assert response.must_confirm
        return response

    async def has_no_message(self) -> bool:
        """Tell if nothing comes. The program cannot get messages after this question."""
        try:
            async with asyncio.timeout(0.1):
                await self.call.read()
        except TimeoutError:
            return True
        return False

    async def confirm(
        self,
        *,
        worked: bool = False,
        reports: dict[int, int] | None = None,
        messages: dict[str, int] | None = None,
    ) -> None:
        message = clock_pb2.Confirmation(
            worked=worked,
            reports=[
                clock_pb2.OrderReports(order=order, count=count)
                for order, count in (reports or {}).items()
            ],
            messages=[
                clock_pb2.MessageCount(program=program, count=count)
                for program, count in (messages or {}).items()
            ],
        )
        await self.call.write(clock_pb2.FollowRequest(confirmation=message))


@dataclass
class RealTime:
    """The time of the computer. Only the test moves it."""

    seconds: float = 0.0

    def read(self) -> float:
        return self.seconds


class World:
    """The clock with two devices, and the connections of the programs."""

    def __init__(
        self, stub: clock_pb2_grpc.ClockAsyncStub, clock: SteppedClock, real_time: RealTime
    ) -> None:
        self.clock = clock
        self.real_time = real_time
        self._stub = stub

    async def silent_devices(self) -> list[str]:
        response = await self._stub.ListSilentDevices(clock_pb2.ListSilentDevicesRequest())
        return list(response.devices)

    async def join(self, name: str) -> Program:
        return await self.send(clock_pb2.FollowRequest(join=clock_pb2.Join(program=name)))

    async def send(self, first: clock_pb2.FollowRequest) -> Program:
        call = self._stub.Follow()
        await call.write(first)
        return Program(call)


@asynccontextmanager
async def _world(*devices: str) -> AsyncIterator[World]:
    real_time = RealTime()
    clock = SteppedClock(devices, real_time.read)
    server = grpc.aio.server()
    clock_pb2_grpc.add_ClockServicer_to_server(SteppedClockService(clock), server)
    port = server.add_insecure_port("127.0.0.1:0")
    await server.start()
    running = asyncio.create_task(clock.run())
    async with grpc.aio.insecure_channel(f"127.0.0.1:{port}") as channel:
        yield World(clock_pb2_grpc.ClockStub(channel), clock, real_time)
    running.cancel()
    await server.stop(None)


@pytest.fixture
async def world() -> AsyncIterator[World]:
    async with _world("arm-2", "inspection-1") as world:
        yield world


async def test_the_scheduler_gets_the_time_after_all_devices_confirmed_it(world: World) -> None:
    arm, machine = await world.join("arm-2"), await world.join("inspection-1")
    scheduler = await world.join("scheduler")
    first = asyncio.create_task(scheduler.next())

    assert (await arm.next()).time == 0.5
    assert (await machine.next()).time == 0.5
    await arm.confirm()
    await asyncio.sleep(0.05)
    assert not first.done()
    await machine.confirm()

    assert (await first).time == 0.5


async def test_the_clock_moves_by_half_a_second_when_all_programs_confirmed(world: World) -> None:
    programs = [await world.join(name) for name in ("arm-2", "inspection-1", "scheduler")]

    times = []
    for _ in range(3):
        for program in programs:
            times.append((await program.next()).time)
            await program.confirm()

    assert times == [0.5] * 3 + [1.0] * 3 + [1.5] * 3


async def test_the_clock_stands_still_until_each_program_is_there(world: World) -> None:
    arm = await world.join("arm-2")
    await arm.next()
    await arm.confirm()

    assert await arm.has_no_message()
    assert world.clock.now == 0.5


async def test_the_devices_get_the_same_time_again_after_work_of_the_scheduler(
    world: World,
) -> None:
    programs = [await world.join(name) for name in ("arm-2", "inspection-1", "scheduler")]
    arm, machine, scheduler = programs
    for program in programs:
        await program.next()
        # The scheduler sends an order, and the arm starts to work on it.
        await program.confirm(worked=program is scheduler)

    assert (await arm.next()).time == 0.5
    assert (await machine.next()).time == 0.5
    await arm.confirm(worked=True)
    await machine.confirm()
    # The work of the arm can be interesting for the scheduler.
    assert (await scheduler.next()).time == 0.5
    await scheduler.confirm()

    assert (await arm.next()).time == 1.0


async def test_the_clock_moves_when_the_devices_had_no_work_from_the_scheduler(
    world: World,
) -> None:
    programs = [await world.join(name) for name in ("arm-2", "inspection-1", "scheduler")]
    arm, machine, scheduler = programs
    for program in programs:
        await program.next()
        await program.confirm(worked=program is scheduler)

    for device in (arm, machine):
        assert (await device.next()).time == 0.5
        await device.confirm()

    assert (await arm.next()).time == 1.0


async def test_the_scheduler_gets_the_number_of_reports_of_each_device(world: World) -> None:
    arm, machine = await world.join("arm-2"), await world.join("inspection-1")
    scheduler = await world.join("scheduler")
    for device, reports in ((arm, {7: 3, 8: 1}), (machine, None)):
        await device.next()
        await device.confirm(worked=True, reports=reports)

    response = await scheduler.next()

    assert [(entry.order, entry.count) for entry in response.reports] == [(7, 3), (8, 1)]


async def test_a_message_between_two_devices_stops_the_clock_until_its_work_is_done(
    world: World,
) -> None:
    arm, machine = await world.join("arm-2"), await world.join("inspection-1")
    scheduler = await world.join("scheduler")
    await arm.next()
    await arm.confirm(worked=True, messages={"inspection-1": 1})
    assert not (await machine.next()).messages
    await machine.confirm()

    # The two devices get the time again, and the receiver knows about the message.
    assert not (await arm.next()).messages
    await arm.confirm(messages={"inspection-1": 1})
    again = await machine.next()
    assert [(entry.program, entry.count) for entry in again.messages] == [("arm-2", 1)]
    await machine.confirm(worked=True, reports={7: 1})

    response = await scheduler.next()
    assert response.time == 0.5
    assert [(entry.order, entry.count) for entry in response.reports] == [(7, 1)]


async def test_a_program_that_connects_again_gets_the_open_time(world: World) -> None:
    arm, machine = await world.join("arm-2"), await world.join("inspection-1")
    await machine.next()
    await machine.confirm()
    await arm.next()
    arm.call.cancel()

    arm = await world.join("arm-2")

    assert (await arm.next()).time == 0.5
    await arm.confirm()
    scheduler = await world.join("scheduler")
    assert (await scheduler.next()).time == 0.5


async def test_a_program_that_is_not_in_the_run_is_refused(world: World) -> None:
    program = await world.join("arm-9")

    assert await program.call.code() is grpc.StatusCode.NOT_FOUND


@pytest.mark.parametrize(
    "message",
    [
        clock_pb2.FollowRequest(confirmation=clock_pb2.Confirmation()),
        clock_pb2.FollowRequest(),
    ],
)
async def test_the_first_message_must_have_the_name(
    world: World, message: clock_pb2.FollowRequest
) -> None:
    program = await world.send(message)

    assert await program.call.code() is grpc.StatusCode.INVALID_ARGUMENT


async def test_the_average_step_does_not_include_the_start_of_the_programs(world: World) -> None:
    programs = [await world.join(name) for name in ("arm-2", "inspection-1", "scheduler")]
    assert world.clock.average_step == 0
    # The first step waits 100 seconds for the programs. The next ones need 2, 3 and 7 seconds.
    for seconds in (100, 2, 3, 7):
        for program in programs:
            await program.next()
            if program is programs[0]:
                world.real_time.seconds += seconds
            await program.confirm()
    await programs[0].next()

    assert world.clock.steps == 4
    assert world.clock.average_step == 4


async def test_a_device_is_silent_until_it_confirms_the_time(world: World) -> None:
    arm, machine = await world.join("arm-2"), await world.join("inspection-1")
    await arm.next()
    await machine.next()
    assert await world.silent_devices() == ["arm-2", "inspection-1"]

    await arm.confirm()

    await _until_silent(world, ["inspection-1"])


async def test_no_device_is_silent_while_the_scheduler_works(world: World) -> None:
    arm, machine = await world.join("arm-2"), await world.join("inspection-1")
    scheduler = await world.join("scheduler")
    for device in (arm, machine):
        await device.next()
        await device.confirm()

    await scheduler.next()

    assert await world.silent_devices() == []


async def test_only_a_device_without_a_connection_is_silent_when_the_others_can_wait_for_it(
    world: World,
) -> None:
    arm, machine = await world.join("arm-2"), await world.join("inspection-1")
    await arm.next()
    await machine.next()
    # The arm waits for a message that the machine did not send.
    await machine.confirm()
    await _until_silent(world, ["arm-2"])

    machine.call.cancel()

    await _until_silent(world, ["inspection-1"])


async def test_a_device_that_connects_again_is_not_the_only_silent_one(world: World) -> None:
    await world.join("arm-2")
    machine = await world.join("inspection-1")
    await machine.next()
    machine.call.cancel()
    await _until_silent(world, ["inspection-1"])

    await world.join("inspection-1")

    await _until_silent(world, ["arm-2", "inspection-1"])


async def _until_silent(world: World, devices: list[str]) -> None:
    """Wait until the world knows the new state of its connections."""
    async with asyncio.timeout(5):
        while await world.silent_devices() != devices:  # noqa: ASYNC110 - the world has no event
            await asyncio.sleep(0.01)
