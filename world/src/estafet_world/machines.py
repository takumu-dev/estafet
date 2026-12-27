"""Which state each machine shows, and which program controls it."""

from collections.abc import Callable, Collection
from enum import Enum, auto

from estafet_world.refusals import UnknownName


class MachineState(Enum):
    """What a machine shows to the people in the factory."""

    WAITS = auto()
    WORKS = auto()
    # The last order failed, or no program controls the machine.
    ERROR = auto()


class MachineControl:
    """The right of one program to set the state of a machine. A later program takes the right."""

    def __init__(self, machine: str, machines: Machines) -> None:
        """Use `Machines.take`, because a machine has only one control."""
        self._machine = machine
        self._machines = machines

    def show(self, state: MachineState) -> None:
        """Show what the machine does."""
        self._machines.show(self._machine, self, state)

    def release(self) -> None:
        """Say that the program controls the machine no more. The machine then shows an error."""
        self.show(MachineState.ERROR)


class Machines:
    """The machines of one run. A machine without a program shows an error."""

    def __init__(
        self, names: Collection[str], show_state: Callable[[str, MachineState], None]
    ) -> None:
        """Take the names from the run file, and what shows each new state of a machine."""
        self._show_state = show_state
        self._controls: dict[str, MachineControl | None] = dict.fromkeys(names)
        for name in names:
            show_state(name, MachineState.ERROR)

    def take(self, machine: str) -> MachineControl | UnknownName:
        """Give the control of a machine to a program."""
        if machine not in self._controls:
            return UnknownName("machine", machine)
        control = MachineControl(machine, self)
        self._controls[machine] = control
        return control

    def show(self, machine: str, control: MachineControl, state: MachineState) -> None:
        """Show the new state, if no later program controls the machine."""
        if self._controls[machine] is control:
            self._show_state(machine, state)
