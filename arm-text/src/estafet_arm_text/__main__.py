"""Starts the program of one arm."""

import sys
from collections.abc import AsyncIterator, Collection
from contextlib import asynccontextmanager

from estafet_common.arm.orders import Orders
from estafet_common.arm.program import ArmProgram, run_program

from estafet_arm_text.commands import Commands
from estafet_arm_text.lines import serve_lines


@asynccontextmanager
async def _serve(address: str, orders: Orders, places: Collection[str]) -> AsyncIterator[None]:
    host, _, port = address.rpartition(":")
    async with serve_lines(host, int(port), Commands(orders, places).answer):
        yield


_PROGRAM = ArmProgram(
    name="estafet-arm-text",
    description="An arm with text commands. See api/arm-text/README.md.",
    address="0.0.0.0:4001",  # the port is open only in Docker
    serve=_serve,
    # The arm says nothing without a question.
    sends_reports=False,
)

if __name__ == "__main__":
    sys.exit(run_program(_PROGRAM))
