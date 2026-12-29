"""What the world program needs from a simulator."""

from collections.abc import Mapping
from dataclasses import dataclass
from enum import Enum, auto
from typing import Protocol

from estafet_common import RunClock
from estafet_common.arm_kinematics import Joints
from estafet_common.storage_axes import AxisPositions


@dataclass(frozen=True, slots=True)
class PartPose:
    """The center of a part, and the direction of its long side seen from above."""

    x: float
    y: float
    z: float
    turn: float


@dataclass(frozen=True, slots=True)
class VehiclePose:
    """The center of a vehicle on the floor, and its direction."""

    x: float
    y: float
    turn: float


@dataclass(frozen=True, slots=True)
class Poses:
    """Where the parts and the vehicles were at one time. The keys are their names."""

    time: float
    parts: Mapping[str, PartPose]
    vehicles: Mapping[str, VehiclePose]


@dataclass(frozen=True, slots=True)
class FingerForce:
    """The last command for the fingers of an arm. A positive force closes them."""

    force: float
    # When the fingers got this force.
    since: float


class LightColor(Enum):
    """The colors of a signal light."""

    GREEN = auto()
    YELLOW = auto()
    RED = auto()


class Simulation(Protocol):
    """The simulated arms, vehicles and parts. Their names are those of the run file."""

    @property
    def clock(self) -> RunClock:
        """The clock of the run. The simulator moves it."""

    def command_joints(self, arm: str, joints: Joints) -> None:
        """Set the target of each joint of an arm."""

    def joints(self, arm: str) -> Joints:
        """Return the real joint positions of an arm."""

    def command_fingers(self, arm: str, force: float) -> None:
        """Set the force of each finger. A positive force closes the fingers."""

    def part_pose(self, part: str) -> PartPose:
        """Return the real position of a part."""

    def command_vehicle(self, vehicle: str, speed: float, turn_speed: float) -> None:
        """Set the speed of a vehicle, in metres and in radians per second."""

    def vehicle_pose(self, vehicle: str) -> VehiclePose:
        """Return the real position of a vehicle."""


class MachineSimulation(Protocol):
    """The simulated machines. Their names are those of the run file."""

    @property
    def clock(self) -> RunClock:
        """The clock of the run. The simulator moves it."""

    def command_machine_part(self, machine: str, part: str, position: float) -> None:
        """Set where a moving part of a machine goes. The part goes there with its own speed."""

    def command_light(self, machine: str, color: LightColor) -> None:
        """Set the color of the signal light of a machine."""


class StorageSimulation(Protocol):
    """The simulated storage robots. Their names are those of the run file."""

    @property
    def clock(self) -> RunClock:
        """The clock of the run. The simulator moves it."""

    def command_axes(self, robot: str, positions: AxisPositions) -> None:
        """Set the target of each axis of a storage robot."""

    def axes(self, robot: str) -> AxisPositions:
        """Return the real positions of the axes of a storage robot."""


class HandSimulation(Protocol):
    """The simulated hands of the arms. Their names are those of the run file."""

    @property
    def clock(self) -> RunClock:
        """The clock of the run. The simulator moves it."""

    def joints(self, arm: str) -> Joints:
        """Return the real joint positions of an arm."""

    def finger_force(self, arm: str) -> FingerForce:
        """Return the last command for the fingers."""

    def finger_ways(self, arm: str) -> tuple[float, float]:
        """Return how far each finger is from its open position."""


class LockSimulation(Protocol):
    """The simulated locks between the parts and the objects that can hold them."""

    @property
    def clock(self) -> RunClock:
        """The clock of the run. The simulator moves it."""

    def poses(self) -> Poses:
        """Return the newest real positions. All of them are from the same time."""

    def close_lock(self, holder: str, part: str) -> None:
        """Ask for a lock that keeps the part where it is now, seen from the holder."""

    def open_lock(self, holder: str, part: str) -> None:
        """Ask to release the part."""

    def lock_is_closed(self, holder: str, part: str) -> bool:
        """Tell if the lock is closed. It obeys a command a little later."""
