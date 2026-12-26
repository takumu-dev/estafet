"""What the world program needs from a simulator."""

from dataclasses import dataclass
from typing import Protocol

from estafet_common import RunClock
from estafet_common.arm_kinematics import Joints


@dataclass(frozen=True, slots=True)
class PartPose:
    """The center of a part, and the direction of its long side seen from above."""

    x: float
    y: float
    z: float
    turn: float


class Simulation(Protocol):
    """The simulated hardware. The names of arms and parts are those of the run file."""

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
