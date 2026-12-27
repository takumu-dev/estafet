"""The two ways to drive a trip: with the hardware of the 3D world, or with the planned times."""

import math
from collections.abc import Callable
from itertools import accumulate, pairwise
from typing import Protocol

from estafet_common.run_clock import ClockHold, RunClock
from estafet_common.run_file import VehicleTrip

from estafet_vehicle.motion import Motion, Speed
from estafet_vehicle.trip import DriveFailure, Pose, Trip

# A trip fails when it needs this much more than its planned time, and these seconds.
_LATE_FACTOR = 3.0
_LATE_SECONDS = 30.0

type OnPoint = Callable[[int], None]
# Gets the time and the position, and returns the speed, or None at the end.
type Steering = Callable[[float, Pose], Speed | DriveFailure | None]


class WheelsLink(Protocol):
    """The motors and the position sensor of the vehicle."""

    async def follow(self, steering: Steering) -> DriveFailure | None:
        """Ask for a speed after each new position, until the steering has no more speed."""


class PlacesLink(Protocol):
    """The places of the calculated world."""

    async def put_part(self, part: str, place: str) -> DriveFailure | None:
        """Put a part into a place immediately."""


def _times(trip: Trip, planned: VehicleTrip) -> list[float]:
    """Return the planned time from the start to each point after it."""
    distances = accumulate(
        math.dist((one.x, one.y), (other.x, other.y)) for one, other in pairwise(trip.points)
    )
    lengths = list(distances)
    return [planned.duration(lengths[-1]) * length / lengths[-1] for length in lengths]


class HardwareDriver:
    """Drives in the 3D world."""

    def __init__(self, wheels: WheelsLink, planned: VehicleTrip, start: Pose) -> None:
        """Stand at the start position."""
        self._wheels = wheels
        self._planned = planned
        self._pose = start

    @property
    def pose(self) -> Pose:
        """The last known position."""
        return self._pose

    async def drive(
        self, trip: Trip, _load: str | None, _hold: ClockHold, on_point: OnPoint
    ) -> DriveFailure | None:
        """Drive to the end of a trip."""
        if not trip.legs:
            return None
        motion = Motion(trip, on_point)
        limit = _times(trip, self._planned)[-1] * _LATE_FACTOR + _LATE_SECONDS
        start: float | None = None

        def steer(time: float, pose: Pose) -> Speed | DriveFailure | None:
            nonlocal start
            start = time if start is None else start
            self._pose = pose
            if time - start > limit:
                return DriveFailure(f"The vehicle does not come to the dock {trip.dock}.")
            return motion.next_speed(time, pose)

        return await self._wheels.follow(steer)


class PlannedDriver:
    """Needs exactly the planned time of the factory file for each trip."""

    def __init__(
        self, vehicle: str, places: PlacesLink, clock: RunClock, planned: VehicleTrip, start: Pose
    ) -> None:
        """Stand at the start position. The part on the tray is in the place `vehicle`."""
        self._vehicle = vehicle
        self._places = places
        self._clock = clock
        self._planned = planned
        self._pose = start

    @property
    def pose(self) -> Pose:
        """The last point where the vehicle was."""
        return self._pose

    async def drive(
        self, trip: Trip, load: str | None, hold: ClockHold, on_point: OnPoint
    ) -> DriveFailure | None:
        """Drive to the end of a trip."""
        if not trip.legs:
            return None
        failure = await self._places.put_part(load, self._vehicle) if load else None
        if failure is not None:
            return failure
        start = self._clock.now
        for number, time in enumerate(_times(trip, self._planned), 1):
            await hold.sleep(start + time - self._clock.now)
            point = trip.points[number]
            self._pose = Pose(point.x, point.y, trip.turn)
            on_point(number)
        return await self._places.put_part(load, trip.dock) if load else None
