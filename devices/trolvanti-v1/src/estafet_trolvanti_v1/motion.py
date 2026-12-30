"""Moves a vehicle with two wheels along a trip.

The vehicle turns on the spot at each point, and it drives straight between the points. The parts
stand on the tray without a holder, so each speed changes slowly.
"""

import math
from collections.abc import Callable
from dataclasses import dataclass

from estafet_common.vehicle_shape import CLEARANCE

from estafet_trolvanti_v1.trip import DriveFailure, Point, Pose, Trip

# Metres and radians per second, and how fast these speeds change in one second.
_MAX_SPEED = 0.8
_ACCELERATION = 0.6
_MAX_TURN_SPEED = 1.2
_TURN_ACCELERATION = 2.0
# The vehicle brakes with a smaller value, because each command needs some time.
_BRAKE_SHARE = 0.8
# Near the target, the speed becomes smaller with the distance. The unit is 1/s.
_APPROACH_RATE = 4.0
# The vehicle is at its target when it is nearer than this, in metres and in radians.
_TOLERANCE = 0.003
_TURN_TOLERANCE = 0.005
# With this speed, the vehicle can stop immediately.
_STOP_SPEED = 0.05
# How the vehicle goes back to its line: radians for each metre, and the largest angle.
_LINE_RATE = 3.0
_MAX_LINE_ANGLE = 0.3
_HEADING_RATE = 3.0


@dataclass(frozen=True, slots=True)
class Speed:
    """Metres and radians per second. A positive value drives forward and turns to the left."""

    forward: float
    turn: float


_STOP = Speed(0.0, 0.0)


def _angle(value: float) -> float:
    """Return the same angle between -π and π."""
    return math.remainder(value, math.tau)


def _speed_for(distance: float, limit: float, acceleration: float) -> float:
    """Return the fastest speed that still permits a stop after a distance."""
    size = abs(distance)
    speed = min(limit, math.sqrt(2 * _BRAKE_SHARE * acceleration * size), _APPROACH_RATE * size)
    return math.copysign(speed, distance)


def _change(speed: float, target: float, step: float) -> float:
    return speed + max(-step, min(step, target - speed))


class Motion:
    """Calculates the speed from the real position, one position after the other."""

    def __init__(self, trip: Trip, on_point: Callable[[int], None]) -> None:
        """Call `on_point` with the number of each point where the vehicle comes."""
        self._trip = trip
        self._on_point = on_point
        self._leg = 0
        self._is_turned = False
        self._speed = _STOP
        self._time: float | None = None

    def brake(self, time: float) -> Speed:
        """Return the speed until the next position while something stops the vehicle."""
        step = 0.0 if self._time is None else time - self._time
        self._time = time
        self._speed = Speed(
            _change(self._speed.forward, 0.0, _ACCELERATION * step),
            _change(self._speed.turn, 0.0, _TURN_ACCELERATION * step),
        )
        return self._speed

    def next_speed(self, time: float, pose: Pose) -> Speed | DriveFailure | None:
        """Return the speed until the next position, or None at the end of the trip."""
        step = 0.0 if self._time is None else time - self._time
        self._time = time
        speed: Speed | DriveFailure | None
        if self._leg == len(self._trip.legs):
            speed = self._turn_to(self._trip.turn, pose, step)
        elif self._is_turned:
            speed = self._drive(pose, step)
        else:
            speed = self._turn_to(self._heading, pose, step)
            if speed is None:
                self._is_turned = True
                speed = _STOP
        if isinstance(speed, Speed):
            self._speed = speed
        return speed

    @property
    def _line(self) -> tuple[Point, Point]:
        points = self._trip.points
        return points[self._leg], points[self._leg + 1]

    @property
    def _heading(self) -> float:
        """The direction of the vehicle on the present leg."""
        start, end = self._line
        direction = math.atan2(end.y - start.y, end.x - start.x)
        return direction + (math.pi if self._trip.legs[self._leg].is_backward else 0.0)

    def _turn_to(self, target: float, pose: Pose, step: float) -> Speed | None:
        """Turn on the spot. Return None when the vehicle has the direction and stands still."""
        rest = _angle(target - pose.turn)
        if abs(rest) <= _TURN_TOLERANCE and abs(self._speed.turn) <= _STOP_SPEED:
            return None
        wanted = _speed_for(rest, _MAX_TURN_SPEED, _TURN_ACCELERATION)
        return Speed(0.0, _change(self._speed.turn, wanted, _TURN_ACCELERATION * step))

    def _drive(self, pose: Pose, step: float) -> Speed | DriveFailure:
        """Drive on the line, and correct small errors to its side."""
        start, end = self._line
        length = math.dist((start.x, start.y), (end.x, end.y))
        dx, dy = (end.x - start.x) / length, (end.y - start.y) / length
        rest = (end.x - pose.x) * dx + (end.y - pose.y) * dy
        side = (pose.y - start.y) * dx - (pose.x - start.x) * dy
        if abs(side) > CLEARANCE:
            return DriveFailure(f"The vehicle left its path before the point {end.name}.")
        if rest <= _TOLERANCE and abs(self._speed.forward) <= _STOP_SPEED:
            self._leg += 1
            self._is_turned = False
            self._on_point(self._leg)
            return _STOP
        sign = -1.0 if self._trip.legs[self._leg].is_backward else 1.0
        wanted = sign * _speed_for(max(0.0, rest), _MAX_SPEED, _ACCELERATION)
        correction = max(-_MAX_LINE_ANGLE, min(_MAX_LINE_ANGLE, -_LINE_RATE * side))
        turn = _HEADING_RATE * _angle(self._heading + correction - pose.turn)
        return Speed(
            _change(self._speed.forward, wanted, _ACCELERATION * step),
            _change(self._speed.turn, turn, _TURN_ACCELERATION * step),
        )
