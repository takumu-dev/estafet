"""An arm of the calculated world. Its orders have the same API as those of the 3D world."""

import asyncio
from collections.abc import AsyncIterator
from dataclasses import dataclass, field

import pytest
from estafet_common import RunClock
from estafet_common.arm.orders import (
    FailureKind,
    MoveFailure,
    MoveOrder,
    MoveReport,
    Orders,
    State,
)
from estafet_common.arm.planned_mover import PlannedMover
from estafet_common.clock_link import OrderReports

PLANNED = 17.0
AWAY = MoveFailure(FailureKind.FAULT, "The world is away.")


@dataclass
class FakePlaces:
    """The places of the calculated world."""

    parts: dict[str, str] = field(default_factory=lambda: {"waiting-1": "B1"})
    away: bool = False

    async def part_in(self, place: str) -> str | MoveFailure:
        return AWAY if self.away else self.parts.get(place, "")

    async def put_part(self, part: str, place: str) -> MoveFailure | None:
        if self.away:
            return AWAY
        self.parts = {name: other for name, other in self.parts.items() if other != part}
        self.parts[place] = part
        return None


@pytest.fixture
def clock() -> RunClock:
    clock = RunClock()
    clock.advance_to(0.5)
    return clock


@pytest.fixture
def places() -> FakePlaces:
    return FakePlaces()


@pytest.fixture
def orders(clock: RunClock, places: FakePlaces) -> Orders:
    return Orders(clock, PlannedMover(places, clock, PLANNED).move)


def _start(orders: Orders, number: int = 1, part: str = "B1") -> AsyncIterator[MoveReport]:
    reports = orders.submit(MoveOrder(number, part, "waiting-1", "inspection-1"))
    assert isinstance(reports, AsyncIterator)
    return reports


async def _run_until_idle(clock: RunClock, time: float) -> None:
    """Do what the clock of the calculated world does for one time."""
    clock.advance_to(time)
    async with asyncio.timeout(1):
        # A new order starts with the next turn of the loop.
        await asyncio.sleep(0)
        await clock.wait_until_idle()


async def test_a_move_takes_exactly_the_planned_time(
    clock: RunClock, places: FakePlaces, orders: Orders
) -> None:
    reports = _start(orders)
    await _run_until_idle(clock, 0.5)

    await _run_until_idle(clock, 17.0)
    last = orders.report(1)
    assert last is not None
    assert last.state is State.RUNNING
    assert places.parts == {"waiting-1": "B1"}

    await _run_until_idle(clock, 17.5)
    async with asyncio.timeout(5):
        states = [report.state async for report in reports]
    last = orders.report(1)
    assert last is not None
    assert (last.accepted_at, last.ended_at) == (0.5, 17.5)
    assert states == [State.ACCEPTED, State.RUNNING, State.DONE]
    assert places.parts == {"inspection-1": "B1"}


async def test_a_part_that_is_not_there_is_a_failure(clock: RunClock, orders: Orders) -> None:
    _start(orders, part="B2")
    await _run_until_idle(clock, 0.5)

    last = orders.report(1)
    assert last is not None
    assert last.failure == MoveFailure(
        FailureKind.NO_PART, "The part B2 is not in the place waiting-1."
    )


async def test_a_world_without_an_answer_is_a_failure(
    clock: RunClock, places: FakePlaces, orders: Orders
) -> None:
    _start(orders)
    await _run_until_idle(clock, 0.5)
    places.away = True

    await _run_until_idle(clock, 17.5)

    last = orders.report(1)
    assert last is not None
    assert (last.state, last.failure) == (State.FAILED, AWAY)


async def test_the_clock_gets_the_number_of_reports_of_the_last_order(
    clock: RunClock, places: FakePlaces, orders: Orders
) -> None:
    assert orders.take_new_reports() is None
    _start(orders, number=7)
    await _run_until_idle(clock, 0.5)
    # The states ACCEPTED and RUNNING.
    assert orders.take_new_reports() == OrderReports(7, 2)
    assert orders.take_new_reports() is None

    await _run_until_idle(clock, 17.5)
    assert orders.take_new_reports() == OrderReports(7, 3)

    places.parts = {"waiting-1": "B1"}
    _start(orders, number=8)
    await _run_until_idle(clock, 17.5)
    assert orders.take_new_reports() == OrderReports(8, 2)
