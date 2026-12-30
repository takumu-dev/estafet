"""Starts the program of one CNC machine."""

import argparse
import asyncio
import logging
import sys
from pathlib import Path

from estafet_common import RunClock
from estafet_common.clock_link import follow_clock, open_channel
from estafet_common.program import READY_FILE, start_log, stop_event
from estafet_common.run_file import RunFile, RunFileError, read_run_file

from estafet_frasmark_m5.jobs import Job, Jobs
from estafet_frasmark_m5.machine_server import Identity, MachineServer
from estafet_frasmark_m5.world_link import GrpcPartPlace, GrpcStateDisplay

_LOG = logging.getLogger("cnc")
# How long the active job can continue after the stop, in seconds of real time.
_JOB_SECONDS = 30.0
# How long the last state of a job has to go to the scheduler, in seconds of real time.
_LAST_STATE_SECONDS = 0.2


async def _serve(run: RunFile, options: argparse.Namespace) -> int:
    machine = next((machine for machine in run.machines if machine.name == options.name), None)
    if machine is None:
        _LOG.error("The run has no machine %s.", options.name)
        return 1
    programs = [program for program in run.programs if program.machine_type == machine.type]
    durations = {program.number: program.duration for program in programs}
    clock = RunClock()
    stop = stop_event()
    server = await MachineServer.create(
        Identity(machine.name, machine.vendor, machine.model), options.url
    )
    async with (
        open_channel(options.clock_address) as clock_channel,
        open_channel(options.link_address) as link_channel,
        asyncio.TaskGroup() as tasks,
    ):
        display = GrpcStateDisplay(link_channel, machine.name)
        displaying = tasks.create_task(display.run())

        async def show(job: Job) -> None:
            display.show(job)
            await server.show(job)

        jobs = Jobs(clock, GrpcPartPlace(link_channel, machine.name), durations, show)
        following = tasks.create_task(
            follow_clock(clock_channel, machine.name, clock, jobs.take_new_reports)
        )
        # The time of the run is necessary for the first job.
        first_time = tasks.create_task(clock.wait_until(sys.float_info.min))
        stopping = tasks.create_task(stop.wait())
        await asyncio.wait([first_time, stopping], return_when=asyncio.FIRST_COMPLETED)
        if stopping.done():
            first_time.cancel()
            following.cancel()
            displaying.cancel()
            return 0
        await server.start(jobs)
        READY_FILE.touch()
        _LOG.info("The machine is ready.")
        await stopping
        await jobs.stop(_JOB_SECONDS)
        await asyncio.sleep(_LAST_STATE_SECONDS)
        await server.stop()
        following.cancel()
        displaying.cancel()
        _LOG.info("The machine stopped.")
    return 0


def main() -> int:
    """Start the program. Return the exit code."""
    parser = argparse.ArgumentParser(prog="estafet-frasmark-m5", description=__doc__)
    parser.add_argument("name", help="the name of the machine in the factory file")
    parser.add_argument("--run-file", type=Path, default=Path("/run/estafet/run.json"))
    parser.add_argument(
        "--url", default="opc.tcp://0.0.0.0:4840"
    )  # the port is open only in Docker
    parser.add_argument("--clock-address", default="world-clock:50052")
    parser.add_argument("--link-address", default="world-link:50051")
    options = parser.parse_args()
    run = read_run_file(options.run_file)
    if isinstance(run, RunFileError):
        _LOG.error("%s", run.reason)
        return 1
    start_log(options.name, run.run)
    # The library writes a line for each call, and warnings about the official definitions.
    logging.getLogger("asyncua").setLevel(logging.ERROR)
    return asyncio.run(_serve(run, options))


if __name__ == "__main__":
    sys.exit(main())
