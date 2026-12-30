"""The arm obeys api/arm-grpc/arm.proto and the rules that are the same for all devices."""

import asyncio
from collections.abc import AsyncIterator

import grpc
import pytest
from estafet_api import arm_pb2, arm_pb2_grpc
from estafet_common.arm.orders import Orders
from estafet_common.arm.testing import PLACES, FakeHardware, make_clock, make_orders
from estafet_ostrimek_t6.service import ArmService


@pytest.fixture
def hardware() -> FakeHardware:
    return FakeHardware(make_clock())


@pytest.fixture
def orders(hardware: FakeHardware) -> Orders:
    return make_orders(hardware)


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


def _request(
    order: int, origin: str = "waiting-1", target: str = "inspection-1"
) -> arm_pb2.MovePartRequest:
    request = arm_pb2.MovePartRequest(order=order, part="B1", to=target)
    # "from" is a word of the Python language.
    setattr(request, "from", origin)
    return request


async def _run(
    arm: arm_pb2_grpc.ArmAsyncStub, request: arm_pb2.MovePartRequest
) -> list[arm_pb2.MoveState]:
    return [state async for state in arm.MovePart(request)]


async def test_an_order_goes_from_accepted_to_done(arm: arm_pb2_grpc.ArmAsyncStub) -> None:
    states = await _run(arm, _request(7))

    assert [state.state for state in states] == [
        arm_pb2.ORDER_STATE_ACCEPTED,
        *[arm_pb2.ORDER_STATE_RUNNING] * 4,
        arm_pb2.ORDER_STATE_DONE,
    ]
    assert {state.order for state in states} == {7}
    assert states[-1].picks == 1


async def test_all_times_are_on_the_clock_of_the_run(arm: arm_pb2_grpc.ArmAsyncStub) -> None:
    states = await _run(arm, _request(7))

    assert states[0].accepted_at == 100.0
    assert not states[0].HasField("ended_at")
    assert 105.0 < states[-1].ended_at < 130.0


async def test_the_same_order_number_does_not_do_the_work_again(
    arm: arm_pb2_grpc.ArmAsyncStub, hardware: FakeHardware
) -> None:
    first = await _run(arm, _request(7))
    second = await _run(arm, _request(7))

    assert second == first[-1:]
    assert hardware.closes == 1


async def test_the_arm_refuses_a_second_order_while_it_is_busy(
    arm: arm_pb2_grpc.ArmAsyncStub, hardware: FakeHardware
) -> None:
    hardware.free.clear()
    states = aiter(arm.MovePart(_request(7)))
    await anext(states)

    with pytest.raises(grpc.aio.AioRpcError) as error:
        await _run(arm, _request(8))

    assert error.value.code() is grpc.StatusCode.FAILED_PRECONDITION
    assert error.value.details() == "The arm is busy with the order 7."
    hardware.free.set()
    # The refused number is free, so the scheduler can use it later.
    assert [state async for state in states][-1].state == arm_pb2.ORDER_STATE_DONE
    again = await _run(arm, _request(8, "inspection-1", "waiting-2"))
    assert again[-1].state == arm_pb2.ORDER_STATE_DONE


async def test_an_order_continues_after_the_connection_stops(
    arm: arm_pb2_grpc.ArmAsyncStub, hardware: FakeHardware
) -> None:
    hardware.free.clear()
    call = arm.MovePart(_request(7))
    await call.read()
    call.cancel()
    state = await arm.GetMove(arm_pb2.GetMoveRequest(order=7))
    assert state.state == arm_pb2.ORDER_STATE_RUNNING

    hardware.free.set()
    states = await _run(arm, _request(7))

    assert states[-1].state == arm_pb2.ORDER_STATE_DONE
    assert await arm.GetMove(arm_pb2.GetMoveRequest(order=7)) == states[-1]
    assert hardware.closes == 1


async def test_a_failed_order_gives_the_reason(
    arm: arm_pb2_grpc.ArmAsyncStub, hardware: FakeHardware
) -> None:
    hardware.misses = 10

    states = await _run(arm, _request(7))

    assert states[-1].state == arm_pb2.ORDER_STATE_FAILED
    assert states[-1].failure == "The arm did not get the part B1 with 3 picks."
    assert states[-1].HasField("ended_at")


@pytest.mark.parametrize(
    ("request_", "reason"),
    [
        (_request(0), "The order number is not positive."),
        (_request(-3), "The order number is not positive."),
        (_request(7, origin="moon"), "The place 'moon' is unknown."),
        (_request(7, target="moon"), "The place 'moon' is unknown."),
    ],
)
async def test_the_arm_refuses_an_order_that_is_not_valid(
    arm: arm_pb2_grpc.ArmAsyncStub, request_: arm_pb2.MovePartRequest, reason: str
) -> None:
    with pytest.raises(grpc.aio.AioRpcError) as error:
        await _run(arm, request_)

    assert error.value.code() is grpc.StatusCode.INVALID_ARGUMENT
    assert error.value.details() == reason


async def test_the_state_of_an_unknown_order_is_not_found(arm: arm_pb2_grpc.ArmAsyncStub) -> None:
    with pytest.raises(grpc.aio.AioRpcError) as error:
        await arm.GetMove(arm_pb2.GetMoveRequest(order=7))

    assert error.value.code() is grpc.StatusCode.NOT_FOUND


async def test_the_active_order_ends_before_the_program_stops(
    arm: arm_pb2_grpc.ArmAsyncStub, hardware: FakeHardware, orders: Orders
) -> None:
    hardware.free.clear()
    states = aiter(arm.MovePart(_request(7)))
    await anext(states)

    stopping = asyncio.create_task(orders.stop(seconds=5))
    await asyncio.sleep(0)
    with pytest.raises(grpc.aio.AioRpcError) as error:
        await _run(arm, _request(8))
    hardware.free.set()
    await stopping

    assert error.value.code() is grpc.StatusCode.UNAVAILABLE
    assert [state async for state in states][-1].state == arm_pb2.ORDER_STATE_DONE


async def test_an_order_that_does_not_end_is_failed_when_the_program_stops(
    arm: arm_pb2_grpc.ArmAsyncStub, hardware: FakeHardware, orders: Orders
) -> None:
    hardware.free.clear()
    states = aiter(arm.MovePart(_request(7)))
    await anext(states)

    await orders.stop(seconds=0.01)

    last = [state async for state in states][-1]
    assert last.state == arm_pb2.ORDER_STATE_FAILED
    assert last.failure == "The arm program stopped."
