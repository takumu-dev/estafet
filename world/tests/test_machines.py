"""The state of each machine in the 3D world, on a real connection."""

import asyncio
from collections.abc import AsyncIterator, Callable
from dataclasses import dataclass, field
from pathlib import Path
from typing import Self

import grpc
import pytest
from estafet_api import world_pb2, world_pb2_grpc
from estafet_common import RunClock
from estafet_common.machine_movements import MACHINE_MOVEMENTS
from estafet_common.run_file import RunFile, read_run_file
from estafet_world.calculated import CalculatedWorld
from estafet_world.machine_hardware import MachineHardware
from estafet_world.machines import Machines
from estafet_world.processes import Processes
from estafet_world.service import WorldLinkService, find_lost_programs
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
    targets: dict[str, list[float]] = field(default_factory=lambda: {name: [0.0] for name in PARTS})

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
async def port(simulation: FakeMachines) -> AsyncIterator[int]:
    run = read_run_file(EXAMPLE)
    assert isinstance(run, RunFile)
    world = CalculatedWorld(run)
    machines = Machines([MACHINE], MachineHardware(run.machines, simulation).show_state)
    server = grpc.aio.server(options=find_lost_programs(0.1))
    world_pb2_grpc.add_WorldLinkServicer_to_server(
        WorldLinkService(world, Processes([MACHINE], world, []), machines), server
    )
    port = server.add_insecure_port("127.0.0.1:0")
    await server.start()
    yield port
    await server.stop(None)


@pytest.fixture
async def link(port: int) -> AsyncIterator[world_pb2_grpc.WorldLinkAsyncStub]:
    async with grpc.aio.insecure_channel(f"127.0.0.1:{port}") as channel:
        yield world_pb2_grpc.WorldLinkStub(channel)


class Network:
    """A network to the server. It can stand still without a closed connection."""

    def __init__(self, port: int) -> None:
        self._port = port
        self._works = asyncio.Event()
        self._works.set()
        self._copies: list[asyncio.Task[None]] = []

    async def __aenter__(self) -> Self:
        self._entry = await asyncio.start_server(self._connect, "127.0.0.1", 0)
        return self

    async def __aexit__(self, *_error: object) -> None:
        self._entry.close()
        self._entry.abort_clients()
        for copy in self._copies:
            copy.cancel()
        await asyncio.gather(*self._copies, return_exceptions=True)

    @property
    def address(self) -> str:
        return f"127.0.0.1:{self._entry.sockets[0].getsockname()[1]}"

    def stand_still(self) -> None:
        self._works.clear()

    async def _connect(self, reader: asyncio.StreamReader, writer: asyncio.StreamWriter) -> None:
        server_reader, server_writer = await asyncio.open_connection("127.0.0.1", self._port)
        self._copies += [
            asyncio.create_task(self._copy(reader, server_writer)),
            asyncio.create_task(self._copy(server_reader, writer)),
        ]

    async def _copy(self, reader: asyncio.StreamReader, writer: asyncio.StreamWriter) -> None:
        try:
            while data := await reader.read(65536):
                await self._works.wait()
                writer.write(data)
        finally:
            writer.close()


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


async def test_a_machine_whose_network_stands_still_shows_an_error(
    simulation: FakeMachines, port: int
) -> None:
    async with Network(port) as network, grpc.aio.insecure_channel(network.address) as channel:
        program = Program(world_pb2_grpc.WorldLinkStub(channel))
        await program.show(WORKS)
        await _wait_for(lambda: simulation.light is LightColor.GREEN)
        # The server also asks a program that shows the same state for a long time.
        await asyncio.sleep(1)
        assert simulation.light is LightColor.GREEN

        network.stand_still()

        await _wait_for(lambda: simulation.light is LightColor.RED)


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
