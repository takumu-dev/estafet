"""Starts Gazebo and the services of the world program."""

import argparse
import asyncio
import logging
import os
import sys
import time
from pathlib import Path

import grpc
from estafet_api import clock_pb2_grpc, world_pb2_grpc
from estafet_common import RunClock
from estafet_common.program import READY_FILE, start_log, stop_event
from estafet_common.run_file import RunFile, RunFileError, read_run_file

from estafet_world.service import ClockService, WorldLinkService
from estafet_world.world import World

_LOG = logging.getLogger("world")
# How long Gazebo can take to load the world, in seconds of real time.
_LOAD_TIMEOUT = 60.0
# The time between two reports of the speed, in seconds of real time.
_REPORT_INTERVAL = 30.0
# How long a connection can stay open after the stop, in seconds of real time.
_CLOSE_SECONDS = 1.0


async def _report_speed(clock: RunClock) -> None:
    """Show how fast the simulation is. 1.00 is real time."""
    while True:
        real, simulated = time.monotonic(), clock.now
        await asyncio.sleep(_REPORT_INTERVAL)
        speed = (clock.now - simulated) / (time.monotonic() - real)
        _LOG.info("The speed of the 3D world is %.2f.", speed)


async def _serve(run: RunFile, options: argparse.Namespace) -> int:
    # Only the container of this program has the libraries of Gazebo.
    from estafet_world.gazebo import Gazebo  # noqa: PLC0415 - see above

    simulator = await asyncio.create_subprocess_exec(
        "gz", "sim", "-s", "-r", "-v", "2", "--seed", str(run.seed), str(options.world)
    )
    stop = asyncio.create_task(stop_event().wait())
    stopped = asyncio.create_task(simulator.wait())
    try:
        gazebo = Gazebo(run, asyncio.get_running_loop())
        if not await gazebo.wait_until_complete(_LOAD_TIMEOUT):
            _LOG.error("Gazebo did not load all arms and parts of the run.")
            return 1

        clock_server = grpc.aio.server()
        clock_pb2_grpc.add_ClockServicer_to_server(ClockService(gazebo.clock), clock_server)
        clock_server.add_insecure_port(options.clock_address)
        link_server = grpc.aio.server()
        world_pb2_grpc.add_WorldLinkServicer_to_server(
            WorldLinkService(World(run, gazebo)), link_server
        )
        link_server.add_insecure_port(options.link_address)
        await clock_server.start()
        await link_server.start()
        READY_FILE.touch()
        _LOG.info("The world is ready.")

        speed = asyncio.create_task(_report_speed(gazebo.clock))
        await asyncio.wait([stop, stopped], return_when=asyncio.FIRST_COMPLETED)
        speed.cancel()
        await link_server.stop(_CLOSE_SECONDS)
        await clock_server.stop(None)
        if stopped.done():
            _LOG.error("Gazebo stopped with the code %d.", stopped.result())
            return 1
        _LOG.info("The world stopped.")
        return 0
    finally:
        if simulator.returncode is None:
            simulator.terminate()
            await stopped


def main() -> int:
    """Start the program. Return the exit code."""
    parser = argparse.ArgumentParser(prog="estafet-world", description=__doc__)
    subcommands = parser.add_subparsers(dest="command", required=True)
    serve = subcommands.add_parser("serve", help="start the simulation")
    serve.add_argument("--run-file", type=Path, default=Path("/run/estafet/run.json"))
    serve.add_argument("--world", type=Path, default=Path("/run/estafet/world.sdf"))
    # Each address is on a different network, so that the scheduler can reach only the clock.
    serve.add_argument("--clock-address", default="world-clock:50052")
    serve.add_argument("--link-address", default="world-link:50051")
    window = subcommands.add_parser("window", help="show the simulation in a window")
    window.add_argument("--layout", default="/run/estafet/window.config")
    options = parser.parse_args()

    if options.command == "window":
        command = ["gz", "sim", "-g", "-v", "1", "--gui-config", options.layout]
        os.execvp("gz", command)  # noqa: S606, S607 - only the layout is not constant
    run = read_run_file(options.run_file)
    if isinstance(run, RunFileError):
        _LOG.error("%s", run.reason)
        return 1
    start_log("world", run.run)
    return asyncio.run(_serve(run, options))


if __name__ == "__main__":
    sys.exit(main())
