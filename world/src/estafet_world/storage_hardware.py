"""The storage robots of the 3D world."""

from collections.abc import Iterable

from estafet_common.run_file import StorageRobot
from estafet_common.storage_axes import START_POSITIONS, AxisPositions

from estafet_world.motion import move_smoothly
from estafet_world.refusals import RobotIsMoving, UnknownName
from estafet_world.simulation import StorageSimulation


class StorageHardware:
    """Moves the axes of the storage robots of one run."""

    def __init__(self, robots: Iterable[StorageRobot], simulation: StorageSimulation) -> None:
        """Know the robots. At the start, each fork is in the middle."""
        self._simulation = simulation
        self._targets = {robot.name: START_POSITIONS for robot in robots}
        self._moving: set[str] = set()

    def positions(self, robot: str) -> AxisPositions | UnknownName:
        """Return the real positions of a robot."""
        if robot not in self._targets:
            return UnknownName("storage robot", robot)
        return self._simulation.axes(robot)

    async def move(
        self, robot: str, target: AxisPositions, duration: float
    ) -> AxisPositions | UnknownName | RobotIsMoving:
        """Move a robot smoothly, and return its real positions at the end."""
        if robot not in self._targets:
            return UnknownName("storage robot", robot)
        if robot in self._moving:
            return RobotIsMoving("storage robot", robot)

        def command(values: tuple[float, ...]) -> None:
            self._targets[robot] = AxisPositions(*values)
            self._simulation.command_axes(robot, self._targets[robot])

        self._moving.add(robot)
        try:
            await move_smoothly(
                self._simulation.clock, self._targets[robot], target, duration, command
            )
        finally:
            self._moving.discard(robot)
        return self._simulation.axes(robot)
