"""The connection to the world program. See api/world/world.proto."""

import grpc
from estafet_api import world_pb2, world_pb2_grpc

from estafet_cnc_opcua.jobs import Unavailable

# The longest time for an answer of the world program, in seconds of real time.
_ANSWER_SECONDS = 10.0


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


def _unavailable(error: grpc.aio.AioRpcError) -> Unavailable:
    return Unavailable(f"The world program did not answer: {error.details()}")
