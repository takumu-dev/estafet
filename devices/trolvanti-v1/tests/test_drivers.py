"""The two drivers, with a small calculation of the wheels in place of the 3D world."""

import asyncio
import math
from dataclasses import dataclass, field
from itertools import pairwise

import pytest
from estafet_common import RunClock
from estafet_common.run_file import VehicleTrip
from estafet_trolvanti_v1.drivers import HardwareDriver, PlannedDriver, Steering, WheelReport
from estafet_trolvanti_v1.messages import Order
from estafet_trolvanti_v1.motion import Speed
from estafet_trolvanti_v1.orders import trip_of
from estafet_trolvanti_v1.trip import DriveFailure, Pose, Trip

PLANNED = VehicleTrip(fixed=6.0, per_meter=1.8)
START = Pose(0.352, 3.348, math.pi / 2 + 0.01)
# The time between two positions, in seconds.
STEP = 0.02


@pytest.fixture
def trip(order: Order) -> Trip:
    result = trip_of(order)
    assert isinstance(result, Trip)
    return result


@dataclass
class FakeWheels:
    """Moves the vehicle exactly with the speed. The speed is one step late."""

    pose: Pose = START
    time: float = 5.0
    # The sideways movement for each metre, for example from a wheel that is not straight.
    drift: float = 0.0
    is_stuck: bool = False
    # Something stops the vehicle between these two times.
    stop: tuple[float, float] = (0.0, 0.0)
    speeds: list[Speed] = field(default_factory=list)
    poses: list[Pose] = field(default_factory=list)
    times: list[float] = field(default_factory=list)

    async def follow(self, steering: Steering) -> DriveFailure | None:
        speed = Speed(0.0, 0.0)
        while True:
            must_stop = self.stop[0] <= self.time < self.stop[1]
            answer = steering(WheelReport(self.time, self.pose, must_stop))
            if not isinstance(answer, Speed):
                return answer
            self._move(speed)
            speed = answer
            self.speeds.append(speed)
            self.poses.append(self.pose)
            self.times.append(self.time)

    def _move(self, speed: Speed) -> None:
        self.time += STEP
        if self.is_stuck:
            return
        turn = self.pose.turn + speed.turn * STEP
        way, side = speed.forward * STEP, self.drift * speed.forward * STEP
        self.pose = Pose(
            self.pose.x + way * math.cos(turn) - side * math.sin(turn),
            self.pose.y + way * math.sin(turn) + side * math.cos(turn),
            math.remainder(turn, math.tau),
        )


@pytest.mark.parametrize("drift", [0.0, 0.02, -0.02])
async def test_the_vehicle_comes_exactly_to_the_dock(trip: Trip, drift: float) -> None:
    wheels, points = FakeWheels(drift=drift), list[int]()

    failure = await HardwareDriver(wheels, PLANNED, START).drive(
        trip, None, RunClock().hold(), points.append
    )

    assert failure is None
    assert points == [1, 2, 3]
    end = trip.points[-1]
    assert wheels.pose.distance_to(end.x, end.y) < 0.01
    assert math.remainder(wheels.pose.turn - trip.turn, math.tau) == pytest.approx(0, abs=0.01)


async def test_the_vehicle_stays_near_its_path_and_needs_approximately_the_planned_time(
    trip: Trip,
) -> None:
    wheels = FakeWheels()

    await HardwareDriver(wheels, PLANNED, START).drive(
        trip, None, RunClock().hold(), lambda _: None
    )

    def distance(pose: Pose) -> float:
        """Return the distance to the nearest leg."""
        points = [(point.x, point.y) for point in trip.points]
        distances = []
        for (ax, ay), (bx, by) in pairwise(points):
            length = math.dist((ax, ay), (bx, by))
            dx, dy = (bx - ax) / length, (by - ay) / length
            along = max(0.0, min(length, (pose.x - ax) * dx + (pose.y - ay) * dy))
            distances.append(pose.distance_to(ax + along * dx, ay + along * dy))
        return min(distances)

    assert max(map(distance, wheels.poses)) < 0.01
    assert wheels.time - 5.0 == pytest.approx(PLANNED.duration(6.5), rel=0.25)


async def test_the_speed_changes_slowly_so_that_the_part_stays_on_the_tray(trip: Trip) -> None:
    wheels = FakeWheels()

    await HardwareDriver(wheels, PLANNED, START).drive(
        trip, None, RunClock().hold(), lambda _: None
    )

    for one, other in pairwise(wheels.speeds):
        # The vehicle stops from a very small speed at once.
        assert abs(other.forward - one.forward) <= max(0.6 * STEP, 0.05) + 1e-9
        assert abs(other.turn - one.turn) <= max(2.0 * STEP, 0.05) + 1e-9
    assert max(abs(speed.forward) for speed in wheels.speeds) == pytest.approx(0.8)


async def test_a_vehicle_that_leaves_its_path_stops(trip: Trip) -> None:
    wheels = FakeWheels(drift=0.5)

    failure = await HardwareDriver(wheels, PLANNED, START).drive(
        trip, None, RunClock().hold(), lambda _: None
    )

    assert isinstance(failure, DriveFailure)
    assert "left its path" in failure.reason


async def test_a_vehicle_that_does_not_move_fails(trip: Trip) -> None:
    wheels = FakeWheels(is_stuck=True)

    failure = await HardwareDriver(wheels, PLANNED, START).drive(
        trip, None, RunClock().hold(), lambda _: None
    )

    assert failure == DriveFailure("The vehicle does not come to the dock inspection-dock-1.")


@pytest.mark.parametrize("begin", [5.0, 6.0, 9.0, 12.0])
async def test_a_vehicle_that_must_stop_brakes_and_then_ends_its_trip(
    trip: Trip, begin: float
) -> None:
    # This is longer than the time after which a trip fails.
    wheels = FakeWheels(stop=(begin, begin + 600.0))

    failure = await HardwareDriver(wheels, PLANNED, START).drive(
        trip, None, RunClock().hold(), lambda _: None
    )

    assert failure is None
    end = trip.points[-1]
    assert wheels.pose.distance_to(end.x, end.y) < 0.01
    during_stop = [
        (time - begin, speed)
        for time, speed in zip(wheels.times, wheels.speeds, strict=True)
        if begin + STEP < time < begin + 600.0
    ]
    assert {speed for seconds, speed in during_stop if seconds > 2.0} == {Speed(0.0, 0.0)}
    # The part stands on the tray without a holder, so the vehicle brakes slowly.
    for (_, one), (_, other) in pairwise(during_stop):
        assert abs(other.forward - one.forward) <= 0.6 * STEP + 1e-9


@dataclass
class FakePlaces:
    """Writes down where the part is."""

    clock: RunClock
    moves: list[tuple[float, str, str]] = field(default_factory=list)
    failure: DriveFailure | None = None
    # The answers for the end of the trip. After them, the trip can end.
    delays: list[float | DriveFailure] = field(default_factory=list)

    async def delay_seconds(self) -> float | DriveFailure:
        return self.delays.pop(0) if self.delays else 0.0

    async def put_part(self, part: str, place: str) -> DriveFailure | None:
        self.moves.append((self.clock.now, part, place))
        return self.failure


async def _run(clock: RunClock, work: asyncio.Task[DriveFailure | None]) -> DriveFailure | None:
    while not work.done():
        for _ in range(5):
            await asyncio.sleep(0)
        clock.advance_to(clock.now + 0.5)
    return work.result()


async def test_a_planned_trip_needs_exactly_the_planned_time(clock: RunClock, trip: Trip) -> None:
    places, passed = FakePlaces(clock), list[tuple[int, float]]()
    driver = PlannedDriver("vehicle-2", places, clock, PLANNED, START)

    work = driver.drive(trip, "B1", clock.hold(), lambda number: passed.append((number, clock.now)))
    assert await _run(clock, asyncio.create_task(work)) is None

    points = [(point.x, point.y) for point in trip.points]
    length = sum(math.dist(a, b) for a, b in pairwise(points))
    end = 5.0 + PLANNED.duration(length)
    assert places.moves[0] == (5.0, "B1", "vehicle-2")
    assert places.moves[1][1:] == ("B1", "inspection-dock-1")
    assert end <= places.moves[1][0] <= end + 0.5
    assert [number for number, _ in passed] == [1, 2, 3]
    assert (driver.pose.x, driver.pose.y) == (3.65, -0.65)


async def test_a_planned_trip_waits_before_its_end_when_something_stops_the_vehicle(
    trip: Trip,
) -> None:
    async def end_with(delays: list[float | DriveFailure]) -> tuple[list[float], object]:
        clock, passed = RunClock(), list[float]()
        places = FakePlaces(clock, delays=delays)
        driver = PlannedDriver("vehicle-2", places, clock, PLANNED, START)
        work = driver.drive(trip, None, clock.hold(), lambda _: passed.append(clock.now))
        failure = await _run(clock, asyncio.create_task(work))
        return passed, failure

    planned, _ = await end_with([])
    late, failure = await end_with([60.0])

    assert failure is None
    assert late == [*planned[:-1], planned[-1] + 60.0]
    away = DriveFailure("The world is away.")
    assert await end_with([away]) == (planned[:-1], away)


async def test_a_planned_trip_fails_when_the_world_refuses_the_part(
    clock: RunClock, trip: Trip
) -> None:
    places = FakePlaces(clock, failure=DriveFailure("The place is full."))
    driver = PlannedDriver("vehicle-2", places, clock, PLANNED, START)

    failure = await driver.drive(trip, "B1", clock.hold(), lambda _: None)

    assert failure == DriveFailure("The place is full.")
