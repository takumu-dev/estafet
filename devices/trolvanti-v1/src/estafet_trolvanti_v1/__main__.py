"""Starts the program of one vehicle."""

import argparse
import asyncio
import logging
import sys
from pathlib import Path

from estafet_common import RunClock
from estafet_common.clock_link import follow_clock, open_channel
from estafet_common.mailbox import Mailbox
from estafet_common.program import READY_FILE, start_log, stop_event
from estafet_common.run_file import RunFile, RunFileError, read_run_file

from estafet_trolvanti_v1.broker_link import BrokerLink, Names
from estafet_trolvanti_v1.drivers import HardwareDriver, PlannedDriver
from estafet_trolvanti_v1.trip import Pose
from estafet_trolvanti_v1.vehicle import Vehicle
from estafet_trolvanti_v1.world_link import GrpcWorldLink

_LOG = logging.getLogger("vehicle")
# How long the active trip can continue after the stop, in seconds of real time.
_TRIP_SECONDS = 30.0
# How long the last state can need, in seconds of real time.
_SEND_SECONDS = 2.0


async def _serve(run: RunFile, options: argparse.Namespace) -> int:
    entry = next((vehicle for vehicle in run.vehicles if vehicle.name == options.name), None)
    if entry is None or run.fleet is None:
        _LOG.error("The run has no vehicle %s.", options.name)
        return 1
    dock = next(place for place in run.places if place.name == entry.start)
    start = Pose(dock.x, dock.y, dock.turn)
    clock, mailbox, stop = RunClock(), Mailbox(), stop_event()
    async with (
        open_channel(options.clock_address) as clock_channel,
        open_channel(options.link_address) as link_channel,
        asyncio.TaskGroup() as tasks,
    ):
        world = GrpcWorldLink(link_channel, entry.name)
        planned = run.fleet.planned_trip
        driver = (
            PlannedDriver(entry.name, world, clock, planned, start)
            if options.planned_moves
            else HardwareDriver(world, planned, start)
        )
        following = tasks.create_task(
            follow_clock(clock_channel, entry.name, clock, mailbox=mailbox)
        )
        # The time of the run is necessary for the first message. After the first step, the run
        # waits until the fleet manager knows the vehicle.
        hold = clock.hold()
        first_time = tasks.create_task(hold.sleep(sys.float_info.min))
        stopping = tasks.create_task(stop.wait())
        await asyncio.wait([first_time, stopping], return_when=asyncio.FIRST_COMPLETED)
        if stopping.done():
            first_time.cancel()
            following.cancel()
            return 0

        link = BrokerLink(
            (options.broker_host, options.broker_port),
            Names(entry.vendor, entry.name, run.fleet.manager.name),
            clock,
            mailbox,
        )
        vehicle = Vehicle(clock, driver, world, dock.name, link.send_state)
        messages = tasks.create_task(link.run(vehicle, READY_FILE.touch))
        known = tasks.create_task(link.wait_until_known())
        await asyncio.wait([known, stopping], return_when=asyncio.FIRST_COMPLETED)
        hold.release()
        if known.done():
            _LOG.info("The vehicle is ready.")
        await stopping

        known.cancel()
        await vehicle.stop(_TRIP_SECONDS)
        sent = tasks.create_task(link.wait_until_sent())
        await asyncio.wait([sent], timeout=_SEND_SECONDS)
        sent.cancel()
        messages.cancel()
        await asyncio.wait([messages])
        following.cancel()
        _LOG.info("The vehicle stopped.")
    return 0


def main() -> int:
    """Start the program. Return the exit code."""
    parser = argparse.ArgumentParser(prog="estafet-trolvanti-v1", description=__doc__)
    parser.add_argument("name", help="the name of the vehicle in the factory file")
    parser.add_argument(
        "--planned-moves",
        action="store_true",
        help="use the planned time of the factory file for each trip, and no wheels",
    )
    parser.add_argument("--run-file", type=Path, default=Path("/run/estafet/run.json"))
    parser.add_argument("--clock-address", default="world-clock:50052")
    parser.add_argument("--link-address", default="world-link:50051")
    parser.add_argument("--broker-host", default="vehicle-broker")
    parser.add_argument("--broker-port", type=int, default=1883)
    options = parser.parse_args()
    run = read_run_file(options.run_file)
    if isinstance(run, RunFileError):
        _LOG.error("%s", run.reason)
        return 1
    start_log(options.name, run.run)
    return asyncio.run(_serve(run, options))


if __name__ == "__main__":
    sys.exit(main())
