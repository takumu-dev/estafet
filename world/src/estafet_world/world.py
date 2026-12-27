"""The functions of the 3D world behind the world link."""

import math
from typing import cast

from estafet_common import RunClock
from estafet_common.arm_kinematics import REST_JOINTS, Joints
from estafet_common.run_file import Part, RunFile

from estafet_world.refusals import ArmIsMoving, UnknownName
from estafet_world.simulation import PartPose, Simulation, VehiclePose

# How often a moving arm gets a new target, in seconds.
_COMMAND_INTERVAL = 0.01
# A part is in a place when its center is not farther away than this, in metres.
_PLACE_TOLERANCE = 0.05
_HEIGHT_TOLERANCE = 0.02


def _smooth(progress: float) -> float:
    """Return a part of the way that starts and ends with no speed and no acceleration."""
    return progress**3 * (10 - 15 * progress + 6 * progress**2)


class World:
    """Moves the arms and the vehicles, and reads the parts of one run."""

    def __init__(self, run: RunFile, simulation: Simulation) -> None:
        """Take the names from the run file."""
        self._simulation = simulation
        self._targets: dict[str, Joints] = {arm.name: REST_JOINTS for arm in run.arms}
        self._moving: set[str] = set()
        self._parts = {part.name: part for part in run.parts}
        self._places = {place.name: place for place in run.places}
        self._vehicles = {vehicle.name for vehicle in run.vehicles}

    @property
    def clock(self) -> RunClock:
        """The clock of the run."""
        return self._simulation.clock

    async def move_joints(
        self, arm: str, target: Joints, duration: float
    ) -> Joints | UnknownName | ArmIsMoving:
        """Move an arm smoothly, and return its real joint positions at the end."""
        if arm not in self._targets:
            return UnknownName("arm", arm)
        if arm in self._moving:
            return ArmIsMoving(arm)
        self._moving.add(arm)
        try:
            await self._follow(arm, target, duration)
        finally:
            self._moving.discard(arm)
        return self._simulation.joints(arm)

    async def _follow(self, arm: str, target: Joints, duration: float) -> None:
        # The way starts at the last target and not at the real position, so that the command has no
        # jump.
        origin = self._targets[arm]
        start = self.clock.now
        progress = 0.0
        while progress < 1.0:
            await self.clock.sleep(_COMMAND_INTERVAL)
            progress = min(1.0, (self.clock.now - start) / duration)
            share = _smooth(progress)
            joints = cast(
                "Joints",
                tuple(a + (b - a) * share for a, b in zip(origin, target, strict=True)),
            )
            self._simulation.command_joints(arm, joints)
            self._targets[arm] = joints

    def set_finger_force(self, arm: str, force: float) -> UnknownName | None:
        """Close the fingers with a positive force, or open them with a negative force."""
        if arm not in self._targets:
            return UnknownName("arm", arm)
        self._simulation.command_fingers(arm, force)
        return None

    def set_vehicle_speed(
        self, vehicle: str, speed: float, turn_speed: float
    ) -> UnknownName | None:
        """Let a vehicle drive with this speed until the next call."""
        if vehicle not in self._vehicles:
            return UnknownName("vehicle", vehicle)
        self._simulation.command_vehicle(vehicle, speed, turn_speed)
        return None

    def vehicle(self, name: str) -> VehiclePose | UnknownName:
        """Return the real position of a vehicle."""
        if name not in self._vehicles:
            return UnknownName("vehicle", name)
        return self._simulation.vehicle_pose(name)

    def part(self, name: str) -> tuple[Part, PartPose] | UnknownName:
        """Return a part and its real position."""
        if name not in self._parts:
            return UnknownName("part", name)
        return self._parts[name], self._simulation.part_pose(name)

    def part_in_place(self, name: str) -> str | UnknownName | None:
        """Return the name of the part that stands in a place."""
        if name not in self._places:
            return UnknownName("place", name)
        place = self._places[name]
        for part in self._parts.values():
            pose = self._simulation.part_pose(part.name)
            distance = math.dist((pose.x, pose.y), (place.x, place.y))
            height = pose.z - part.height / 2 - place.z
            if distance <= _PLACE_TOLERANCE and abs(height) <= _HEIGHT_TOLERANCE:
                return part.name
        return None
