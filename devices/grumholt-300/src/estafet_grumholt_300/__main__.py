"""Starts the program of one arm."""

import sys
from collections.abc import AsyncIterator, Collection
from contextlib import asynccontextmanager

from estafet_common.arm.orders import Orders
from estafet_common.arm.program import ArmProgram, run_program

from estafet_grumholt_300.commands import Commands
from estafet_grumholt_300.lines import serve_lines

# How long a connection can stay open after the last order, in seconds of real time. The scheduler
# asks one time in each second of the run, and the 3D world can be slower than real time.
_CLOSE_SECONDS = 3.0


@asynccontextmanager
async def _serve(address: str, orders: Orders, places: Collection[str]) -> AsyncIterator[None]:
    host, _, port = address.rpartition(":")
    commands = Commands(orders, places)
    async with serve_lines(host, int(port), commands.answer, _CLOSE_SECONDS):
        yield


_PROGRAM = ArmProgram(
    name="estafet-grumholt-300",
    description="An arm with text commands. See api/arm-text/README.md.",
    address="0.0.0.0:4001",  # the port is open only in Docker
    serve=_serve,
    # The arm says nothing without a question.
    sends_reports=False,
)

if __name__ == "__main__":
    sys.exit(run_program(_PROGRAM))
