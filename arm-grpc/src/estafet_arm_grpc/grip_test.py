"""Tests in the 3D world if the arm holds each part of the run.

The arm moves each part many times between the waiting places and the machine. A pick is good when
the arm gets the part on the first try. No other program can use the arm during the test.
"""

import argparse
import asyncio
import itertools
import sys
from pathlib import Path

import grpc
from estafet_api import arm_pb2, arm_pb2_grpc
from estafet_common.run_file import RunFile, RunFileError, read_run_file

# The orders of the scheduler start at 1. The test uses the first free numbers after this one.
_FIRST_ORDER = 1_000_000


def _show(text: str) -> None:
    print(text, flush=True)  # noqa: T201 - this is the output of the command


class _Test:
    """Moves the parts of a run, and counts the good picks."""

    def __init__(self, arm: arm_pb2_grpc.ArmAsyncStub, run: RunFile) -> None:
        self._arm = arm
        self._machine = run.machines[0].name
        self._waiting = [place.name for place in run.places if place.type == "waiting"]
        self._places = {part.name: part.start for part in run.parts}
        self._starts = dict(self._places)
        self._numbers = itertools.count(_FIRST_ORDER)

    async def count_good_picks(self, part: str, count: int) -> int:
        """Move a part to the machine and back to the rack, again and again."""
        good = 0
        for index in range(count):
            target = self._machine if index % 2 == 0 else self._next_waiting_place(part, index)
            state = await self._move(part, target)
            done = state.state == arm_pb2.ORDER_STATE_DONE
            good += done and state.picks == 1
            if not done:
                break
        if self._places[part] != self._starts[part]:
            # The next part needs the machine, and the next test needs the part in its first place.
            await self._move(part, self._starts[part])
        return good

    def _next_waiting_place(self, part: str, index: int) -> str:
        """Return a free place, and a different one each time, so that all places are tested."""
        taken = {place for name, place in self._places.items() if name != part}
        free = [place for place in self._waiting if place not in taken]
        return free[index // 2 % len(free)]

    async def _move(self, part: str, target: str) -> arm_pb2.MoveState:
        origin = self._places[part]
        request = arm_pb2.MovePartRequest(order=await self._free_number(), part=part, to=target)
        setattr(request, "from", origin)
        state = [state async for state in self._arm.MovePart(request)][-1]
        if state.state == arm_pb2.ORDER_STATE_DONE:
            self._places[part] = target
        seconds = state.ended_at - state.accepted_at
        _show(f"{part} {origin} -> {target}: {state.picks} picks, {seconds:.1f} s {state.failure}")
        return state

    async def _free_number(self) -> int:
        """Return a number that the arm does not know. The arm does not do a known order again."""
        while True:
            number = next(self._numbers)
            try:
                await self._arm.GetMove(arm_pb2.GetMoveRequest(order=number))
            except grpc.aio.AioRpcError as error:
                if error.code() is grpc.StatusCode.NOT_FOUND:
                    return number
                raise


async def _run_test(run: RunFile, address: str, count: int) -> int:
    async with grpc.aio.insecure_channel(address) as channel:
        test = _Test(arm_pb2_grpc.ArmStub(channel), run)
        results = [(part, await test.count_good_picks(part.name, count)) for part in run.parts]
    for part, good in results:
        _show(f"{part.shape}: {good} of {count} picks were good")
    return 0 if all(good == count for _, good in results) else 1


def main() -> int:
    """Run the test. Return the exit code."""
    parser = argparse.ArgumentParser(prog="grip-test", description=__doc__)
    parser.add_argument("--run-file", type=Path, default=Path("/run/estafet/run.json"))
    parser.add_argument("--address", default="localhost:50051")
    parser.add_argument("--count", type=int, default=20, help="the picks for each part")
    options = parser.parse_args()
    run = read_run_file(options.run_file)
    if isinstance(run, RunFileError):
        _show(run.reason)
        return 1
    return asyncio.run(_run_test(run, options.address, options.count))


if __name__ == "__main__":
    sys.exit(main())
