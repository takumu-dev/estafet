"""Starts the program of one arm."""

import argparse
import asyncio
import logging
import sys
from pathlib import Path

import grpc
from estafet_api import arm_pb2_grpc
from estafet_common import RunClock
from estafet_common.clock_link import follow_clock, open_channel
from estafet_common.program import READY_FILE, start_log, stop_event
from estafet_common.run_file import RunFile, RunFileError, read_run_file

from estafet_arm_grpc.mover import Mover
from estafet_arm_grpc.orders import Orders
from estafet_arm_grpc.planned_mover import PlannedMover
from estafet_arm_grpc.service import ArmService
from estafet_arm_grpc.world_link import GrpcPlacesLink, GrpcWorldLink

_LOG = logging.getLogger("arm")
# How long a connection can stay open after the last order, in seconds of real time.
_CLOSE_SECONDS = 1.0
# How long the active order can continue after the stop, in seconds of real time. A movement needs
# less time, so the arm does not stop with a part in the air.
_ORDER_SECONDS = 30.0


async def _serve(run: RunFile, options: argparse.Namespace) -> int:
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
        following = tasks.create_task(
            follow_clock(clock_channel, arm.name, clock, orders.take_new_reports)
        )
        # The time of the run is necessary for the first order.
        first_time = tasks.create_task(clock.wait_until(sys.float_info.min))
        stopping = tasks.create_task(stop.wait())
        await asyncio.wait([first_time, stopping], return_when=asyncio.FIRST_COMPLETED)
        if stopping.done():
            first_time.cancel()
            following.cancel()
            return 0
        server = grpc.aio.server()
        arm_pb2_grpc.add_ArmServicer_to_server(ArmService(orders, places), server)
        server.add_insecure_port(options.address)
        await server.start()
        READY_FILE.touch()
        _LOG.info("The arm is ready.")
        await stopping
        # First the last states go to the scheduler, and then the connections close.
        await orders.stop(_ORDER_SECONDS)
        await server.stop(_CLOSE_SECONDS)
        following.cancel()
        _LOG.info("The arm stopped.")
    return 0


def main() -> int:
    """Start the program. Return the exit code."""
    parser = argparse.ArgumentParser(prog="estafet-arm-grpc", description=__doc__)
    parser.add_argument("name", help="the name of the arm in the factory file")
    parser.add_argument(
        "--planned-moves",
        action="store_true",
        help="use the planned time of the factory file for each move, and no joints",
    )
    parser.add_argument("--run-file", type=Path, default=Path("/run/estafet/run.json"))
    parser.add_argument("--address", default="0.0.0.0:50051")  # the port is open only in Docker
    parser.add_argument("--clock-address", default="world-clock:50052")
    parser.add_argument("--link-address", default="world-link:50051")
    options = parser.parse_args()
    run = read_run_file(options.run_file)
    if isinstance(run, RunFileError):
        _LOG.error("%s", run.reason)
        return 1
    start_log(options.name, run.run)
    return asyncio.run(_serve(run, options))


if __name__ == "__main__":
    sys.exit(main())
