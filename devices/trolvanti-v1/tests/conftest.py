import asyncio
import json
from collections.abc import Callable
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any

import pytest
from estafet_common import RunClock
from estafet_common.run_clock import ClockHold
from estafet_trolvanti_v1.messages import Order, StateBody, read_order
from estafet_trolvanti_v1.trip import DriveFailure, Pose, Trip
from estafet_trolvanti_v1.vehicle import Vehicle

VDA5050 = Path(__file__).parents[3] / "api/vda5050"


type ReadExample = Callable[[str], dict[str, Any]]


@pytest.fixture
def example() -> ReadExample:
    """Read an example that the tests of the fleet manager also use."""

    def read(name: str) -> dict[str, Any]:
        text = (VDA5050 / f"examples/{name}.json").read_text(encoding="utf-8")
        content: dict[str, Any] = json.loads(text)
        return content

    return read


@pytest.fixture
def order(example: ReadExample) -> Order:
    """The order of the example, from the machining to the inspection."""
    result = read_order(json.dumps(example("order")).encode())
    assert isinstance(result, Order)
    return result


@dataclass
class FakeDriver:
    """A driver that goes to the next point when the test says so."""

    pose: Pose = field(default_factory=lambda: Pose(0.35, 3.35, 1.57))
    loads: list[str | None] = field(default_factory=list)
    failure: DriveFailure | None = None
    go_on: asyncio.Queue[None] = field(default_factory=asyncio.Queue)

    async def drive(
        self, trip: Trip, load: str | None, _hold: ClockHold, on_point: Callable[[int], None]
    ) -> DriveFailure | None:
        self.loads.append(load)
        for number, leg in enumerate(trip.legs, 1):
            await self.go_on.get()
            if self.failure is not None:
                return self.failure
            self.pose = Pose(leg.end.x, leg.end.y, trip.turn)
            on_point(number)
        return None


@dataclass
class FakeTray:
    """The tray in each dock."""

    parts: dict[str, str] = field(default_factory=dict)
    failure: DriveFailure | None = None

    async def part_in(self, dock: str) -> str | DriveFailure | None:
        return self.failure or self.parts.get(dock)


@pytest.fixture
def clock() -> RunClock:
    clock = RunClock()
    clock.advance_to(5.0)
    return clock


@pytest.fixture
def driver() -> FakeDriver:
    return FakeDriver()


@pytest.fixture
def tray() -> FakeTray:
    return FakeTray()


@pytest.fixture
def states() -> list[StateBody]:
    return []


@pytest.fixture
def vehicle(
    clock: RunClock, driver: FakeDriver, tray: FakeTray, states: list[StateBody]
) -> Vehicle:
    return Vehicle(clock, driver, tray, "machining-dock-2", states.append)
