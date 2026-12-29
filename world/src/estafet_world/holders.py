"""The objects that can hold a part in the 3D world, and when they hold it.

There are two types. A gripper takes a part: the hand of an arm, and the fork of a storage robot. On
a stand, a part only stands: a place, and the tray of a vehicle.
"""

import math
from collections.abc import Iterable, Mapping
from dataclasses import dataclass
from enum import Enum, auto
from typing import Protocol

from estafet_common.arm_kinematics import (
    FINGER_GAP,
    GRIP_HEIGHT,
    PLACE_TOLERANCE,
    HandPose,
    hand_pose,
)
from estafet_common.part_locks import holders_of_places
from estafet_common.run_file import Arm, Part, Place, RunFile, StorageRobot
from estafet_common.vehicle_shape import TRAY_HEIGHT

from estafet_world.simulation import HandSimulation, PartPose, Poses, StorageSimulation

# The part still falls when it is higher than this above the surface.
_STAND_HEIGHT_TOLERANCE = 0.001

# The arm goes to the real position of the part, so the part is very near to the correct position.
_HAND_TOLERANCE = 0.01
_HAND_TURN_TOLERANCE = 0.1
# The fingers touch a part when the space between them is its width. They press it a little
# together, and a part that is not parallel to them needs more space.
_FINGERS_TOUCH = 0.0003
_FINGERS_PASSED = 0.002
# The fingers of a hand are closed after this time. The arm goes up a little later.
_FINGERS_CLOSE_SECONDS = 0.45

_FORK_TOLERANCE = 0.02
# How far the part can be above or below the fork that carries it. The positions of the parts are a
# little older than those of the fork.
_FORK_HEIGHT_TOLERANCE = 0.006
# The heights of the fork in a place, from the surface. The fork goes in and out below the first
# one, and does not touch the part there. Above the second one, the part is free from the surface.
_FORK_NEAR = -0.008
_FORK_CARRIES = 0.005


@dataclass(frozen=True, slots=True)
class Offset:
    """How far the lower side of a part is from its correct position, in metres."""

    x: float
    y: float
    z: float

    @property
    def aside(self) -> float:
        """The distance, seen from above."""
        return math.hypot(self.x, self.y)

    @property
    def distance(self) -> float:
        """The distance, also with the height."""
        return math.hypot(self.x, self.y, self.z)


class Holder(Protocol):
    """An object that can hold a part."""

    @property
    def name(self) -> str:
        """The name for people."""

    @property
    def model(self) -> str:
        """The object in the 3D world that has the locks."""

    def offset(self, part: Part, poses: Poses) -> Offset:
        """Return how far a part is from the correct position."""


class Stand(Holder, Protocol):
    """An object on which a part stands."""

    def carries(self, offset: Offset) -> bool:
        """Tell if a part with this offset is in the correct position. It can still move."""


class Grip(Enum):
    """What a gripper does with a part."""

    NONE = auto()
    # The gripper takes the part now, so nothing else can hold it.
    TAKES = auto()
    HOLDS = auto()
    # The gripper tries to take the part, but the part is not in the correct position.
    MISSES = auto()


@dataclass(frozen=True, slots=True)
class Try:
    """A try of a gripper to take a part."""

    start: float
    # What to say about the nearest part, if the gripper has none.
    problem: str


class Gripper(Holder, Protocol):
    """An object that takes a part and carries it."""

    def grip(self, part: Part, poses: Poses) -> Grip:
        """Tell what the gripper does with a part that is not locked to it."""

    def keeps(self) -> bool:
        """Tell if the gripper continues to hold the part that is locked to it."""

    def last_try(self) -> Try | None:
        """Return the last try to take a part, if it is complete and a part must be there."""


@dataclass(frozen=True, slots=True)
class PlaceStand:
    """A place that does not move."""

    model: str
    place: Place

    @property
    def name(self) -> str:
        """The name of the place."""
        return self.place.name

    def offset(self, part: Part, poses: Poses) -> Offset:
        """Return how far a part is from the center of the place."""
        pose = poses.parts[part.name]
        place = self.place
        return Offset(pose.x - place.x, pose.y - place.y, _lower_side(part, pose) - place.z)

    def carries(self, offset: Offset) -> bool:
        """Tell if the part is in the place."""
        return _stands(offset)


@dataclass(frozen=True, slots=True)
class Tray:
    """The tray of a vehicle."""

    name: str

    @property
    def model(self) -> str:
        """The vehicle has the locks."""
        return self.name

    def offset(self, part: Part, poses: Poses) -> Offset:
        """Return how far a part is from the center of the tray, seen from the vehicle."""
        pose, vehicle = poses.parts[part.name], poses.vehicles[self.name]
        x, y = pose.x - vehicle.x, pose.y - vehicle.y
        cos, sin = math.cos(vehicle.turn), math.sin(vehicle.turn)
        return Offset(x * cos + y * sin, y * cos - x * sin, _lower_side(part, pose) - TRAY_HEIGHT)

    def carries(self, offset: Offset) -> bool:
        """Tell if the part is on the tray."""
        return _stands(offset)


@dataclass(frozen=True, slots=True)
class Hand:
    """The hand of an arm. It holds a part with two fingers."""

    arm: Arm
    simulation: HandSimulation

    @property
    def name(self) -> str:
        """The name of the arm."""
        return self.arm.name

    @property
    def model(self) -> str:
        """The arm has the locks."""
        return self.arm.name

    def offset(self, part: Part, poses: Poses) -> Offset:
        """Return how far a part is from the point between the fingers."""
        pose, hand = poses.parts[part.name], self._pose()
        return Offset(
            pose.x - self.arm.x - hand.x,
            pose.y - self.arm.y - hand.y,
            _lower_side(part, pose) - (hand.z - GRIP_HEIGHT),
        )

    def grip(self, part: Part, poses: Poses) -> Grip:
        """Tell if the fingers close, and if they already touch a part in the correct position."""
        command = self.simulation.finger_force(self.arm.name)
        offset = self.offset(part, poses)
        # The hand is the same after half a turn.
        turn = math.remainder(poses.parts[part.name].turn - self._pose().turn, math.pi)
        if (
            command.force <= 0
            or offset.distance > _HAND_TOLERANCE
            or abs(turn) > _HAND_TURN_TOLERANCE
        ):
            return Grip.NONE
        space = FINGER_GAP - sum(self.simulation.finger_ways(self.arm.name)) - part.width
        if space > _FINGERS_TOUCH:
            return Grip.NONE if self._is_closed() else Grip.TAKES
        return Grip.HOLDS if space >= -_FINGERS_PASSED else Grip.NONE

    def keeps(self) -> bool:
        """Return True until the fingers open."""
        return self.simulation.finger_force(self.arm.name).force > 0

    def last_try(self) -> Try | None:
        """Return the last time when the fingers closed, if they are still closed."""
        if not self._is_closed():
            return None
        return Try(
            start=self.simulation.finger_force(self.arm.name).since,
            problem="is the nearest one, but is not between the fingers",
        )

    def _is_closed(self) -> bool:
        command = self.simulation.finger_force(self.arm.name)
        time = self.simulation.clock.now - command.since
        return command.force > 0 and time >= _FINGERS_CLOSE_SECONDS

    def _pose(self) -> HandPose:
        return hand_pose(self.simulation.joints(self.arm.name))


@dataclass(frozen=True, slots=True)
class Fork:
    """The fork of a storage robot. It goes below a part and lifts it."""

    robot: StorageRobot
    # The cells and the transfer places of the robot.
    places: tuple[Place, ...]
    simulation: StorageSimulation

    @property
    def name(self) -> str:
        """The name of the robot."""
        return self.robot.name

    @property
    def model(self) -> str:
        """The robot has the locks."""
        return self.robot.name

    def offset(self, part: Part, poses: Poses) -> Offset:
        """Return how far a part is from the middle of the fork."""
        pose = poses.parts[part.name]
        x, y, height = self._position()
        return Offset(pose.x - x, pose.y - y, _lower_side(part, pose) - height)

    def grip(self, part: Part, poses: Poses) -> Grip:
        """Tell if the fork comes up below a part, and if it carries it."""
        offset = self.offset(part, poses)
        lift = self._lift()
        if lift is None or lift >= _FORK_CARRIES:
            holds = offset.aside <= _FORK_TOLERANCE and abs(offset.z) <= _FORK_HEIGHT_TOLERANCE
            return Grip.HOLDS if holds else Grip.NONE
        # The surface of this place carries the part, or carried it a moment ago.
        is_near = lift >= _FORK_NEAR and abs(offset.z) <= -_FORK_NEAR + _FORK_HEIGHT_TOLERANCE
        if not is_near or offset.aside > PLACE_TOLERANCE:
            return Grip.NONE
        return Grip.TAKES if offset.aside <= _FORK_TOLERANCE else Grip.MISSES

    def keeps(self) -> bool:
        """Return True until the fork puts the part down in a place."""
        lift = self._lift()
        return lift is None or lift >= _FORK_CARRIES

    def last_try(self) -> Try | None:
        """Return None, because the fork also goes up without a part."""
        return None

    def _lift(self) -> float | None:
        """Return how high the fork is above the surface of the place where it is, if any."""
        x, y, height = self._position()
        return next(
            (
                height - place.z
                for place in self.places
                if math.dist((x, y), (place.x, place.y)) <= PLACE_TOLERANCE
                and abs(height - place.z) <= PLACE_TOLERANCE
            ),
            None,
        )

    def _position(self) -> tuple[float, float, float]:
        """Return the middle of the upper side of the fork, in the factory."""
        axes = self.simulation.axes(self.robot.name)
        cos, sin = math.cos(self.robot.turn), math.sin(self.robot.turn)
        # Seen from the transfer places, the robot goes along its lane to the right.
        x = self.robot.x + axes.reach * cos + axes.along * sin
        y = self.robot.y + axes.reach * sin - axes.along * cos
        return x, y, axes.height


def grippers_of(
    run: RunFile, hands: HandSimulation, forks: StorageSimulation
) -> tuple[Gripper, ...]:
    """Return all hands and forks of a run."""
    places = {place.name: place for place in run.places}
    return (
        *(Hand(arm, hands) for arm in run.arms),
        *(Fork(robot, _places_of(robot, places), forks) for robot in run.storage_robots),
    )


def stands_of(run: RunFile) -> tuple[Stand, ...]:
    """Return all places that do not move, and all trays."""
    models = holders_of_places(run)
    return (
        *(PlaceStand(models[place.name], place) for place in run.places if place.name in models),
        *(Tray(vehicle.name) for vehicle in run.vehicles),
    )


def nearest[AnyHolder: Holder](
    holders: Iterable[AnyHolder], part: Part, poses: Poses
) -> tuple[AnyHolder, Offset]:
    """Return the holder with the shortest way to its correct position, and how far this is."""
    offsets = ((holder, holder.offset(part, poses)) for holder in holders)
    return min(offsets, key=lambda pair: pair[1].distance)


def _places_of(robot: StorageRobot, places: Mapping[str, Place]) -> tuple[Place, ...]:
    return tuple(places[name] for name in robot.places)


def _lower_side(part: Part, pose: PartPose) -> float:
    return pose.z - part.height / 2


def _stands(offset: Offset) -> bool:
    return offset.aside <= PLACE_TOLERANCE and abs(offset.z) <= _STAND_HEIGHT_TOLERANCE
