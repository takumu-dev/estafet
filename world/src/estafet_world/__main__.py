"""Starts one of the two worlds, and the services for the other programs."""

import argparse
import asyncio
import logging
import os
import sys
from collections.abc import AsyncIterator, Callable
from contextlib import asynccontextmanager
from pathlib import Path

import grpc
from estafet_api import clock_pb2_grpc, world_pb2_grpc
from estafet_common.problems_file import ProblemsFile, ProblemsFileError, read_problems_file
from estafet_common.program import READY_FILE, start_log, stop_event
from estafet_common.run_file import RunFile, RunFileError, read_run_file

from estafet_world.calculated import CalculatedWorld
from estafet_world.delays import Delays, delay_kinds_of
from estafet_world.holders import grippers_of, stands_of
from estafet_world.machine_hardware import MachineHardware
from estafet_world.machines import Machines, MachineState
from estafet_world.part_locks import PartLocks
from estafet_world.problem_server import ProblemServer
from estafet_world.processes import Places, Processes
from estafet_world.service import (
    ArmHardwareService,
    CalculatedMovesService,
    ClockService,
    SteppedClockService,
    StorageHardwareService,
    VehicleHardwareService,
    WorldLinkService,
)
from estafet_world.speed import SpeedReport
from estafet_world.steps import SCHEDULER, SteppedClock
from estafet_world.storage_hardware import StorageHardware
from estafet_world.world import World

_LOG = logging.getLogger("world")
# How long Gazebo can take to load the world, and then to lock the parts, in seconds of real time.
_LOAD_TIMEOUT = 60.0
# How long the parts can take to stand still in their places at the start, in seconds.
_LOCK_TIMEOUT = 5.0
# How long a connection can stay open after the stop, in seconds of real time.
_CLOSE_SECONDS = 1.0


@asynccontextmanager
async def _serve(
    options: argparse.Namespace,
    clock: clock_pb2_grpc.ClockServicer,
    link_server: grpc.aio.Server,
    delays: Delays,
) -> AsyncIterator[None]:
    """Give the services to the other programs during the block."""
    clock_server = grpc.aio.server()
    clock_pb2_grpc.add_ClockServicer_to_server(clock, clock_server)
    clock_server.add_insecure_port(options.clock_address)
    link_server.add_insecure_port(options.link_address)
    await clock_server.start()
    await link_server.start()
    host, port = options.problems_address.rsplit(":", 1)
    with ProblemServer(delays, (host, int(port))).serving():
        READY_FILE.touch()
        _LOG.info("The world is ready.")
        yield
    await link_server.stop(_CLOSE_SECONDS)
    await clock_server.stop(None)


def _devices(run: RunFile) -> list[str]:
    names = [device.name for device in (*run.arms, *run.machines, *run.storage_robots)]
    if run.fleet is not None:
        names += [run.fleet.manager.name, *(vehicle.name for vehicle in run.fleet.vehicles)]
    return names


def _programs(run: RunFile) -> list[str]:
    return [*_devices(run), SCHEDULER]


def _link_server(
    run: RunFile,
    places: Places,
    problems: ProblemsFile,
    show_state: Callable[[str, MachineState], None],
    delays: Delays,
) -> grpc.aio.Server:
    """Make the server with the functions that both worlds have."""
    names = [machine.name for machine in run.machines]
    processes = Processes(names, places, problems.problems)
    link = WorldLinkService(places, processes, Machines(names, show_state), delays)
    server = grpc.aio.server()
    world_pb2_grpc.add_WorldLinkServicer_to_server(link, server)
    return server


def _show_nothing(_machine: str, _state: MachineState) -> None:
    """Do nothing, because the calculated world has no lights and no moving parts."""


async def _simulate(run: RunFile, problems: ProblemsFile, options: argparse.Namespace) -> int:
    # Only the container of the 3D world has the libraries of Gazebo.
    from estafet_world.gazebo import Gazebo  # noqa: PLC0415 - see above

    simulator = await asyncio.create_subprocess_exec(
        "gz", "sim", "-s", "-r", "-v", "2", "--seed", str(run.seed), str(options.world)
    )
    stop = asyncio.create_task(stop_event().wait())
    stopped = asyncio.create_task(simulator.wait())
    try:
        gazebo = Gazebo(run, asyncio.get_running_loop())
        if not await gazebo.wait_until_complete(_LOAD_TIMEOUT):
            _LOG.error("Gazebo did not load all robots, vehicles and parts of the run.")
            return 1

        locks = PartLocks(run.parts, grippers_of(run, gazebo, gazebo), stands_of(run), gazebo)
        locking = asyncio.create_task(locks.lock_all(_LOCK_TIMEOUT))
        # The clock of the run stands still when Gazebo does. Thus this also needs real time.
        await asyncio.wait(
            [stop, stopped, locking], timeout=_LOAD_TIMEOUT, return_when=asyncio.FIRST_COMPLETED
        )
        if not locking.done():
            locking.cancel()
            if stop.done():
                return 0
            _LOG.error("Gazebo stopped before all parts had their locks.")
            return 1
        if free := locking.result():
            _LOG.error("These parts do not stand in their places: %s.", ", ".join(free))
            return 1

        world = World(run, gazebo)
        machines = MachineHardware(run.machines, gazebo)
        delays = Delays(delay_kinds_of(run), lambda: gazebo.clock.now)
        link_server = _link_server(run, world, problems, machines.show_state, delays)
        world_pb2_grpc.add_ArmHardwareServicer_to_server(ArmHardwareService(world), link_server)
        world_pb2_grpc.add_VehicleHardwareServicer_to_server(
            VehicleHardwareService(world, delays), link_server
        )
        world_pb2_grpc.add_StorageHardwareServicer_to_server(
            StorageHardwareService(StorageHardware(run.storage_robots, gazebo)), link_server
        )
        async with _serve(options, ClockService(gazebo.clock, _programs(run)), link_server, delays):
            speed = SpeedReport(gazebo.clock, options.speed)
            reports = asyncio.create_task(speed.repeat())
            holding = asyncio.create_task(locks.repeat())
            await asyncio.wait([stop, stopped, holding], return_when=asyncio.FIRST_COMPLETED)
            reports.cancel()
            speed.show_average()
            if holding.done():
                # Only an error in the code ends this task. The parts then have no locks.
                holding.result()
            holding.cancel()
        if stopped.done():
            _LOG.error("Gazebo stopped with the code %d.", stopped.result())
            return 1
        _LOG.info("The world stopped.")
        return 0
    finally:
        if simulator.returncode is None:
            simulator.terminate()
            await stopped


async def _calculate(run: RunFile, problems: ProblemsFile, options: argparse.Namespace) -> int:
    stop = stop_event()
    clock = SteppedClock(_devices(run))
    world = CalculatedWorld(run)
    delays = Delays(delay_kinds_of(run), lambda: clock.now)
    link_server = _link_server(run, world, problems, _show_nothing, delays)
    world_pb2_grpc.add_CalculatedMovesServicer_to_server(CalculatedMovesService(world), link_server)
    async with _serve(options, SteppedClockService(clock), link_server, delays):
        moving = asyncio.create_task(clock.run())
        await stop.wait()
        moving.cancel()
    _LOG.info(
        "The world stopped after %d clock steps with an average of %.2f ms.",
        clock.steps,
        clock.average_step * 1000,
    )
    return 0


def main() -> int:
    """Start the program. Return the exit code."""
    parser = argparse.ArgumentParser(prog="estafet-world", description=__doc__)
    subcommands = parser.add_subparsers(dest="command", required=True)
    simulate = subcommands.add_parser("simulate", help="start the 3D world")
    simulate.add_argument("--world", type=Path, default=Path("/run/estafet/world.sdf"))
    simulate.add_argument("--speed", type=float, default=1.0, help="the speed in the world file")
    calculate = subcommands.add_parser("calculate", help="start the fast world without 3D")
    for command in (simulate, calculate):
        command.add_argument("--run-file", type=Path, default=Path("/run/estafet/run.json"))
        command.add_argument("--problems", type=Path, default=Path("/run/estafet/problems.json"))
        # Each address is on a different network, so that the scheduler can reach only the clock,
        # and only the web page can make problems.
        command.add_argument("--clock-address", default="world-clock:50052")
        command.add_argument("--link-address", default="world-link:50051")
        command.add_argument("--problems-address", default="world-problems:8080")
    window = subcommands.add_parser("window", help="show the simulation in a window")
    window.add_argument("--layout", default="/run/estafet/window.config")
    options = parser.parse_args()

    if options.command == "window":
        window_command = ["gz", "sim", "-g", "-v", "1", "--gui-config", options.layout]
        os.execvp("gz", window_command)  # noqa: S606, S607 - only the layout is not constant
    run = read_run_file(options.run_file)
    if isinstance(run, RunFileError):
        _LOG.error("%s", run.reason)
        return 1
    start_log("world", run.run)
    problems = read_problems_file(options.problems)
    if isinstance(problems, ProblemsFileError):
        _LOG.error("%s", problems.reason)
        return 1
    start = _simulate if options.command == "simulate" else _calculate
    return asyncio.run(start(run, problems, options))


if __name__ == "__main__":
    sys.exit(main())
