"""The start and the stop of an arm program. Each arm adds its own API for the scheduler."""

import argparse
import asyncio
import logging
import sys
from collections.abc import Callable, Collection
from contextlib import AbstractAsyncContextManager
from dataclasses import dataclass
from pathlib import Path

from estafet_common import RunClock
from estafet_common.arm.mover import Mover
from estafet_common.arm.orders import Orders
from estafet_common.arm.planned_mover import PlannedMover
from estafet_common.arm.world_link import GrpcPlacesLink, GrpcWorldLink
from estafet_common.clock_link import follow_clock, open_channel
from estafet_common.program import READY_FILE, start_log, stop_event
from estafet_common.run_file import RunFile, RunFileError, read_run_file

_LOG = logging.getLogger("arm")
# How long the active order can continue after the stop, in seconds of real time. A movement needs
# less time, so the arm does not stop with a part in the air.
_ORDER_SECONDS = 30.0


@dataclass(frozen=True, slots=True)
class KnownNames:
    """The names that an order can have, as in the run file."""

    places: Collection[str]
    parts: Collection[str]


# Opens the API at an address for these orders with these names, and closes it at the end.
type Serve = Callable[[str, Orders, KnownNames], AbstractAsyncContextManager[None]]


@dataclass(frozen=True, slots=True)
class ArmProgram:
    """The part of an arm program that is different for each API."""

    name: str
    description: str
    # The address where the program waits for the scheduler.
    address: str
    serve: Serve
    # The arm sends each new state by itself. The clock of a fast run then waits until the scheduler
    # has all of them. An answer to a question of the scheduler does not count.
    sends_reports: bool


async def _run(program: ArmProgram, run: RunFile, options: argparse.Namespace) -> int:
    arm = next((arm for arm in run.arms if arm.name == options.name), None)
    if arm is None:
        _LOG.error("The run has no arm %s.", options.name)
        return 1
    places = {place.name: place for place in run.places if place.area == arm.area}
    clock = RunClock()
    stop = stop_event()
    async with (
        open_channel(options.clock_address) as clock_channel,
        open_channel(options.link_address) as link_channel,
        asyncio.TaskGroup() as tasks,
    ):
        if options.planned_moves:
            planned = PlannedMover(GrpcPlacesLink(link_channel), clock, run.planned_arm_move)
            orders = Orders(clock, planned.move)
        else:
            mover = Mover(arm, places, GrpcWorldLink(link_channel, arm.name), clock)
            orders = Orders(clock, mover.move)
        take_new_reports = orders.take_new_reports if program.sends_reports else lambda: None
        following = tasks.create_task(
            follow_clock(clock_channel, arm.name, clock, take_new_reports)
        )
        # The time of the run is necessary for the first order.
        first_time = tasks.create_task(clock.wait_until(sys.float_info.min))
        stopping = tasks.create_task(stop.wait())
        await asyncio.wait([first_time, stopping], return_when=asyncio.FIRST_COMPLETED)
        if stopping.done():
            first_time.cancel()
            following.cancel()
            return 0
        names = KnownNames(places, [part.name for part in run.parts])
        async with program.serve(options.address, orders, names):
            READY_FILE.touch()
            _LOG.info("The arm is ready.")
            await stopping
            # First the last states go to the scheduler, and then the connections close.
            await orders.stop(_ORDER_SECONDS)
        following.cancel()
        _LOG.info("The arm stopped.")
    return 0


def run_program(program: ArmProgram) -> int:
    """Read the command line, and run the program of one arm. Return the exit code."""
    parser = argparse.ArgumentParser(prog=program.name, description=program.description)
    parser.add_argument("name", help="the name of the arm in the factory file")
    parser.add_argument(
        "--planned-moves",
        action="store_true",
        help="use the planned time of the factory file for each move, and no joints",
    )
    parser.add_argument("--run-file", type=Path, default=Path("/run/estafet/run.json"))
    parser.add_argument("--address", default=program.address)
    parser.add_argument("--clock-address", default="world-clock:50052")
    parser.add_argument("--link-address", default="world-link:50051")
    options = parser.parse_args()
    run = read_run_file(options.run_file)
    if isinstance(run, RunFileError):
        _LOG.error("%s", run.reason)
        return 1
    start_log(options.name, run.run)
    return asyncio.run(_run(program, run, options))
