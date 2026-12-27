"""The two drivers, with a small calculation of the wheels in place of the 3D world."""

import asyncio
import math
from dataclasses import dataclass, field
from itertools import pairwise

import pytest
from estafet_common import RunClock
from estafet_common.run_file import VehicleTrip
from estafet_vehicle.drivers import HardwareDriver, PlannedDriver, Steering
from estafet_vehicle.messages import Order
from estafet_vehicle.motion import Speed
from estafet_vehicle.orders import trip_of
from estafet_vehicle.trip import DriveFailure, Pose, Trip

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
    speeds: list[Speed] = field(default_factory=list)
    poses: list[Pose] = field(default_factory=list)

    async def follow(self, steering: Steering) -> DriveFailure | None:
        speed = Speed(0.0, 0.0)
        while True:
            answer = steering(self.time, self.pose)
            if not isinstance(answer, Speed):
                return answer
            self._move(speed)
            speed = answer
            self.speeds.append(speed)
            self.poses.append(self.pose)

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


@dataclass
class FakePlaces:
    """Writes down where the part is."""

    clock: RunClock
    moves: list[tuple[float, str, str]] = field(default_factory=list)
    failure: DriveFailure | None = None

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


async def test_a_planned_trip_fails_when_the_world_refuses_the_part(
    clock: RunClock, trip: Trip
) -> None:
    places = FakePlaces(clock, failure=DriveFailure("The place is full."))
    driver = PlannedDriver("vehicle-2", places, clock, PLANNED, START)

    failure = await driver.drive(trip, "B1", clock.hold(), lambda _: None)

    assert failure == DriveFailure("The place is full.")
