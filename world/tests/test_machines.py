"""The state of each machine in the 3D world, on a real connection."""

import asyncio
import dataclasses
import math
from collections import defaultdict
from collections.abc import AsyncIterator, Callable
from dataclasses import dataclass, field
from pathlib import Path

import grpc
import pytest
from estafet_api import world_pb2, world_pb2_grpc
from estafet_common import RunClock
from estafet_common.machine_movements import MACHINE_MOVEMENTS
from estafet_common.run_file import RunFile, read_run_file
from estafet_world.calculated import CalculatedWorld
from estafet_world.delays import Delays
from estafet_world.machine_hardware import MachineHardware
from estafet_world.machines import Machines, MachineState
from estafet_world.processes import Processes
from estafet_world.service import WorldLinkService
from estafet_world.simulation import LightColor

EXAMPLE = Path(__file__).parents[2] / "api/run-file/example.json"
MACHINE = "inspection-1"
PARTS = {part.name: part for part in MACHINE_MOVEMENTS["inspection"]}
AT_START = dict.fromkeys(PARTS, 0.0)

WAITS = world_pb2.MACHINE_STATE_WAITS
WORKS = world_pb2.MACHINE_STATE_WORKS
ERROR = world_pb2.MACHINE_STATE_ERROR

type _State = world_pb2.MachineState.ValueType


@dataclass
class FakeMachines:
    """Moving parts that remember their targets."""

    clock: RunClock = field(default_factory=RunClock)
    light: LightColor | None = None
    targets: dict[str, list[float]] = field(
        default_factory=lambda: defaultdict(lambda: [0.0], {name: [0.0] for name in PARTS})
    )

    def command_machine_part(self, machine: str, part: str, position: float) -> None:
        assert machine == MACHINE
        self.targets[part].append(position)

    def command_light(self, machine: str, color: LightColor) -> None:
        assert machine == MACHINE
        self.light = color

    @property
    def goals(self) -> dict[str, float]:
        """Where each part goes now."""
        return {name: targets[-1] for name, targets in self.targets.items()}

    async def run(self, seconds: float) -> None:
        """Let the simulation continue in steps of 0.01 seconds."""
        for _ in range(round(seconds / 0.01)):
            self.clock.advance_to(self.clock.now + 0.01)
            await asyncio.sleep(0)
            await asyncio.sleep(0)


async def _wait_for(condition: Callable[[], bool]) -> None:
    for _ in range(5000):
        if condition():
            return
        await asyncio.sleep(0.001)
    pytest.fail("The machine does not show the state.")


@pytest.fixture
def simulation() -> FakeMachines:
    return FakeMachines()


@pytest.fixture
def silent_seconds() -> float:
    """After this time without a message, a machine has no program."""
    return 5.0


@pytest.fixture
async def link(
    simulation: FakeMachines, silent_seconds: float
) -> AsyncIterator[world_pb2_grpc.WorldLinkAsyncStub]:
    run = read_run_file(EXAMPLE)
    assert isinstance(run, RunFile)
    world = CalculatedWorld(run)
    machines = Machines([MACHINE], MachineHardware(run.machines, simulation).show_state)
    server = grpc.aio.server()
    service = WorldLinkService(
        world,
        Processes([MACHINE], world, []),
        machines,
        Delays({}, lambda: 0.0),
        silent_seconds=silent_seconds,
    )
    world_pb2_grpc.add_WorldLinkServicer_to_server(service, server)
    port = server.add_insecure_port("127.0.0.1:0")
    await server.start()
    async with grpc.aio.insecure_channel(f"127.0.0.1:{port}") as channel:
        yield world_pb2_grpc.WorldLinkStub(channel)
    await server.stop(None)


class Program:
    """The program of a machine, with an open call."""

    def __init__(self, link: world_pb2_grpc.WorldLinkAsyncStub) -> None:
        self.call = link.ShowMachineState()

    async def show(self, state: _State, machine: str = MACHINE) -> None:
        await self.call.write(world_pb2.ShowMachineStateRequest(machine=machine, state=state))


@pytest.fixture
async def program(link: world_pb2_grpc.WorldLinkAsyncStub) -> Program:
    return Program(link)


async def test_a_machine_without_a_program_shows_an_error(
    simulation: FakeMachines, link: world_pb2_grpc.WorldLinkAsyncStub
) -> None:
    assert link is not None
    assert simulation.light is LightColor.RED
    assert simulation.goals == AT_START


@pytest.mark.parametrize(
    ("state", "color"),
    [(WAITS, LightColor.YELLOW), (WORKS, LightColor.GREEN), (ERROR, LightColor.RED)],
)
async def test_the_light_has_the_color_of_the_state(
    simulation: FakeMachines,
    program: Program,
    state: _State,
    color: LightColor,
) -> None:
    other = WORKS if state != WORKS else WAITS
    await program.show(other)
    await _wait_for(lambda: simulation.light not in {LightColor.RED, color})

    await program.show(state)

    await _wait_for(lambda: simulation.light is color)


@pytest.mark.parametrize("state", [WAITS, ERROR])
async def test_the_parts_move_only_while_the_machine_works_and_then_go_back(
    simulation: FakeMachines, program: Program, state: _State
) -> None:
    await program.show(WAITS)
    await _wait_for(lambda: simulation.light is LightColor.YELLOW)
    await simulation.run(5)
    assert all(targets == [0.0] for targets in simulation.targets.values())

    await program.show(WORKS)
    await _wait_for(lambda: simulation.light is LightColor.GREEN)
    await simulation.run(30)
    assert all(target != 0.0 for target in simulation.goals.values())

    await program.show(state)
    await _wait_for(lambda: simulation.light is not LightColor.GREEN)
    assert simulation.goals == AT_START
    counts = {name: len(targets) for name, targets in simulation.targets.items()}
    await simulation.run(30)
    assert {name: len(targets) for name, targets in simulation.targets.items()} == counts


async def test_a_machine_that_works_longer_moves_longer(
    simulation: FakeMachines, program: Program
) -> None:
    await program.show(WORKS)
    await _wait_for(lambda: simulation.light is LightColor.GREEN)

    counts = []
    for _ in range(3):
        await simulation.run(20)
        counts.append(len(simulation.targets["carriage"]))

    assert counts[0] < counts[1] < counts[2]


async def test_a_part_gets_its_next_target_when_it_reaches_the_last_one(
    simulation: FakeMachines, program: Program
) -> None:
    carriage = PARTS["carriage"]
    first, second = list(zip(range(2), carriage.targets(0.0), strict=False))
    await program.show(WORKS)
    await _wait_for(lambda: simulation.goals["carriage"] == first[1])

    await simulation.run(abs(first[1]) / carriage.speed - 0.05)
    assert simulation.goals["carriage"] == first[1]
    await simulation.run(0.1)
    assert simulation.goals["carriage"] == second[1]


async def test_a_tool_that_turns_stops_at_the_end_of_its_turn() -> None:
    run = read_run_file(EXAMPLE)
    assert isinstance(run, RunFile)
    simulation = FakeMachines()
    hardware = MachineHardware([dataclasses.replace(run.machines[0], type="cnc")], simulation)
    tool = next(part for part in MACHINE_MOVEMENTS["cnc"] if part.name == "tool")
    turn = 2 * math.pi

    hardware.show_state(MACHINE, MachineState.WORKS)
    await simulation.run(3.4 * turn / tool.speed)
    hardware.show_state(MACHINE, MachineState.WAITS)

    assert simulation.goals["tool"] == pytest.approx(4 * turn)


async def test_the_same_state_again_does_not_start_the_movement_again(
    simulation: FakeMachines, program: Program
) -> None:
    await program.show(WORKS)
    await _wait_for(lambda: simulation.light is LightColor.GREEN)
    await simulation.run(1)
    simulation.light = None

    await program.show(WORKS)

    await _wait_for(lambda: simulation.light is LightColor.GREEN)
    await simulation.run(0.05)
    assert len(simulation.targets["probe"]) == 2


async def test_a_machine_whose_program_is_lost_shows_an_error_and_stops(
    simulation: FakeMachines, program: Program
) -> None:
    await program.show(WORKS)
    await _wait_for(lambda: simulation.light is LightColor.GREEN)

    program.call.cancel()

    await _wait_for(lambda: simulation.light is LightColor.RED)
    assert simulation.goals == AT_START


@pytest.mark.parametrize("silent_seconds", [0.2])
async def test_a_machine_whose_program_stands_still_shows_an_error_and_stops(
    simulation: FakeMachines, program: Program
) -> None:
    for _ in range(4):
        await program.show(WORKS)
        await asyncio.sleep(0.1)
    assert simulation.light is LightColor.GREEN

    # The program keeps the call open, and sends nothing.
    await _wait_for(lambda: simulation.light is LightColor.RED)

    assert simulation.goals == AT_START
    assert await program.call.code() is grpc.StatusCode.DEADLINE_EXCEEDED


async def test_a_machine_whose_program_ends_shows_an_error(
    simulation: FakeMachines, program: Program
) -> None:
    await program.show(WORKS)
    await _wait_for(lambda: simulation.light is LightColor.GREEN)

    await program.call.done_writing()

    assert isinstance(await program.call, world_pb2.ShowMachineStateResponse)
    assert simulation.light is LightColor.RED


async def test_the_end_of_an_old_connection_does_not_change_the_state(
    simulation: FakeMachines, program: Program, link: world_pb2_grpc.WorldLinkAsyncStub
) -> None:
    await program.show(WORKS)
    await _wait_for(lambda: simulation.light is LightColor.GREEN)
    again = Program(link)
    await again.show(WAITS)
    await _wait_for(lambda: simulation.light is LightColor.YELLOW)

    await program.show(WORKS)
    await program.call.done_writing()
    await program.call

    assert simulation.light is LightColor.YELLOW


async def test_a_refused_call_does_not_take_the_control(
    simulation: FakeMachines, program: Program, link: world_pb2_grpc.WorldLinkAsyncStub
) -> None:
    await program.show(WAITS)
    await _wait_for(lambda: simulation.light is LightColor.YELLOW)
    other = Program(link)
    await other.show(world_pb2.MACHINE_STATE_UNSPECIFIED)
    assert await other.call.code() is grpc.StatusCode.INVALID_ARGUMENT

    await program.show(WORKS)

    await _wait_for(lambda: simulation.light is LightColor.GREEN)


async def test_a_state_that_does_not_exist_and_an_unknown_machine_are_refused(
    simulation: FakeMachines, link: world_pb2_grpc.WorldLinkAsyncStub
) -> None:
    for machine, state, code in (
        (MACHINE, world_pb2.MACHINE_STATE_UNSPECIFIED, grpc.StatusCode.INVALID_ARGUMENT),
        ("moon", WORKS, grpc.StatusCode.NOT_FOUND),
    ):
        program = Program(link)
        await program.show(state, machine)

        with pytest.raises(grpc.aio.AioRpcError) as error:
            await program.call
        assert error.value.code() is code
    assert simulation.light is LightColor.RED
