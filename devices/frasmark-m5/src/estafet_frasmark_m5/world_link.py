"""The connection to the world program. See api/world/world.proto."""

import asyncio
import contextlib
import logging
from collections.abc import AsyncIterator, Mapping
from types import MappingProxyType

import grpc
from estafet_api import world_pb2, world_pb2_grpc

from estafet_frasmark_m5.jobs import Job, State, Unavailable

_LOG = logging.getLogger("cnc")

# The longest time for an answer of the world program, in seconds of real time.
_ANSWER_SECONDS = 10.0
# The time between two tries to connect, in seconds of real time.
_RETRY_SECONDS = 1.0
# How often the machine shows the same state again, in seconds of real time. The world program thus
# knows that this program still works.
_REPEAT_SECONDS = 2.0
# What the machine shows for each state of its last job.
_MACHINE_STATES: Mapping[State, world_pb2.MachineState.ValueType] = MappingProxyType(
    {
        State.ACCEPTED: world_pb2.MACHINE_STATE_WORKS,
        State.RUNNING: world_pb2.MACHINE_STATE_WORKS,
        State.DONE: world_pb2.MACHINE_STATE_WAITS,
        State.FAILED: world_pb2.MACHINE_STATE_ERROR,
    }
)


class GrpcPartPlace:
    """The place for a part in the machine, behind the world link."""

    def __init__(
        self, channel: grpc.aio.Channel, machine: str, answer_seconds: float = _ANSWER_SECONDS
    ) -> None:
        """Use the place of the machine with this name."""
        self._stub = world_pb2_grpc.WorldLinkStub(channel)
        self._machine = machine
        self._answer_seconds = answer_seconds

    async def part(self) -> str | Unavailable:
        """Return the name of the part in the machine. It is empty when there is no part."""
        request = world_pb2.GetPlaceRequest(place=self._machine)
        try:
            return (await self._stub.GetPlace(request, timeout=self._answer_seconds)).part
        except grpc.aio.AioRpcError as error:
            return _unavailable(error)

    async def start_step(self, order: int) -> float | Unavailable:
        """Say that the machine starts to work on its part, and return the extra seconds."""
        request = world_pb2.StartProcessRequest(machine=self._machine, order=order)
        try:
            # Only an inspection finds that a part is not good, so the other field has no meaning.
            answer = await self._stub.StartProcess(request, timeout=self._answer_seconds)
        except grpc.aio.AioRpcError as error:
            return _unavailable(error)
        return answer.extra_seconds

    async def delay_seconds(self) -> float | Unavailable:
        """Return how many seconds longer the work takes now. It is 0 when the work can end."""
        request = world_pb2.GetDelayRequest(device=self._machine)
        try:
            return (await self._stub.GetDelay(request, timeout=self._answer_seconds)).seconds
        except grpc.aio.AioRpcError as error:
            return _unavailable(error)


class GrpcStateDisplay:
    """Shows what the machine does in its signal light and in its moving parts."""

    def __init__(
        self, channel: grpc.aio.Channel, machine: str, repeat_seconds: float = _REPEAT_SECONDS
    ) -> None:
        """Use the machine with this name. It waits until its first job."""
        self._repeat_seconds = repeat_seconds
        self._stub = world_pb2_grpc.WorldLinkStub(channel)
        self._machine = machine
        self._state: world_pb2.MachineState.ValueType = world_pb2.MACHINE_STATE_WAITS
        self._changed = asyncio.Event()

    def show(self, job: Job) -> None:
        """Show the new state of a job. The job does not wait for the display."""
        self._state = _MACHINE_STATES[job.state]
        self._changed.set()

    async def run(self) -> None:
        """Keep the connection open. After a lost connection, show the last state again."""
        while True:
            # The requests of an earlier call can still wait for their own event.
            self._changed = asyncio.Event()
            try:
                await self._stub.ShowMachineState(
                    self._requests(self._changed), wait_for_ready=True
                )
            except grpc.aio.AioRpcError as error:
                _LOG.warning("The machine cannot show its state: %s", error.details())
            await asyncio.sleep(_RETRY_SECONDS)

    async def _requests(
        self, changed: asyncio.Event
    ) -> AsyncIterator[world_pb2.ShowMachineStateRequest]:
        while True:
            changed.clear()
            yield world_pb2.ShowMachineStateRequest(machine=self._machine, state=self._state)
            with contextlib.suppress(TimeoutError):
                await asyncio.wait_for(changed.wait(), self._repeat_seconds)


def _unavailable(error: grpc.aio.AioRpcError) -> Unavailable:
    return Unavailable(f"The world program did not answer: {error.details()}")
