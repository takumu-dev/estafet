"""The moving parts and the signal lights of the machines in the 3D world."""

import asyncio
import functools
from collections.abc import Callable, Iterable, Mapping
from types import MappingProxyType

from estafet_common import RunClock
from estafet_common.machine_movements import MACHINE_MOVEMENTS, MovingPart
from estafet_common.run_file import Machine

from estafet_world.machines import MachineState
from estafet_world.simulation import LightColor, MachineSimulation

LIGHT_COLORS: Mapping[MachineState, LightColor] = MappingProxyType(
    {
        MachineState.WAITS: LightColor.YELLOW,
        MachineState.WORKS: LightColor.GREEN,
        MachineState.ERROR: LightColor.RED,
    }
)
# A part does not get its targets faster than this, also when two stops are at the same position.
_SHORTEST_WAY_SECONDS = 0.1


class _PartMover:
    """Moves one part while its machine works, and then brings it to its rest position."""

    def __init__(self, part: MovingPart, clock: RunClock, command: Callable[[float], None]) -> None:
        self._part = part
        self._clock = clock
        self._command = command
        self._origin = 0.0
        self._target = 0.0
        self._left_at = 0.0
        self._work: asyncio.Task[None] | None = None

    def start(self) -> None:
        """Move the part from now on. A part that moves already continues."""
        if self._work is None:
            self._work = asyncio.create_task(self._visit_targets())

    def stop(self) -> None:
        """Bring the part to its rest position."""
        if self._work is not None:
            self._work.cancel()
            self._work = None
            self._go(self._part.rest(self._position()))

    async def _visit_targets(self) -> None:
        for target in self._part.targets(self._position()):
            self._go(target)
            await self._clock.sleep(self._way_seconds())

    def _go(self, target: float) -> None:
        self._origin, self._target, self._left_at = self._position(), target, self._clock.now
        self._command(target)

    def _way_seconds(self) -> float:
        way = abs(self._target - self._origin) / self._part.speed
        return max(way, _SHORTEST_WAY_SECONDS)

    def _position(self) -> float:
        """Return where the part is. Its speed is constant, so the time gives the position."""
        progress = min(1.0, (self._clock.now - self._left_at) / self._way_seconds())
        return self._origin + (self._target - self._origin) * progress


class MachineHardware:
    """Shows the state of each machine of one run."""

    def __init__(self, machines: Iterable[Machine], simulation: MachineSimulation) -> None:
        """Take the moving parts from the type of each machine."""
        self._simulation = simulation
        self._movers = {
            machine.name: [
                _PartMover(
                    part,
                    simulation.clock,
                    functools.partial(simulation.command_machine_part, machine.name, part.name),
                )
                for part in MACHINE_MOVEMENTS.get(machine.type, ())
            ]
            for machine in machines
        }

    def show_state(self, machine: str, state: MachineState) -> None:
        """Set the signal light of a machine, and move its parts only while it works."""
        self._simulation.command_light(machine, LIGHT_COLORS[state])
        for mover in self._movers[machine]:
            if state is MachineState.WORKS:
                mover.start()
            else:
                mover.stop()
