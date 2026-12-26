"""The connection to the world program. See api/clock/ and api/world/."""

import asyncio
import logging
from collections.abc import Callable
from typing import cast

import grpc
from estafet_api import clock_pb2, clock_pb2_grpc, world_pb2, world_pb2_grpc
from estafet_common import RunClock
from estafet_common.arm_kinematics import Joints

from estafet_arm_grpc.mover import PartPose
from estafet_arm_grpc.orders import MoveFailure, OrderReports

_LOG = logging.getLogger("arm")
# The time between two tries to connect, in seconds of real time.
_RETRY_SECONDS = 1.0
# The longest time for an answer of the world program, in seconds of real time. A movement gets more
# time, because the 3D world can be slower than real time.
ANSWER_SECONDS = 10.0
_SLOWEST_WORLD = 1 / 3


def open_channel(address: str) -> grpc.aio.Channel:
    """Open a connection that tries again each second.

    The library waits up to 2 minutes after some failures. The arm would then not know the time.
    """
    pause = int(_RETRY_SECONDS * 1000)
    options = [
        ("grpc.initial_reconnect_backoff_ms", pause),
        ("grpc.max_reconnect_backoff_ms", pause),
    ]
    return grpc.aio.insecure_channel(address, options=options)


async def follow_clock(
    channel: grpc.aio.Channel,
    program: str,
    clock: RunClock,
    take_new_reports: Callable[[], OrderReports | None],
) -> None:
    """Move the clock with the time of the run. Connect again when the connection stops.

    The clock of the calculated world stands still until this program confirms the time. The program
    does this when no work holds its own clock.
    """
    stub = clock_pb2_grpc.ClockStub(channel)
    # What the world must know. After a lost connection, the world asks for the same time again.
    confirmation = clock_pb2.Confirmation()
    while True:
        try:
            call = stub.Follow(wait_for_ready=True)
            await call.write(clock_pb2.FollowRequest(join=clock_pb2.Join(program=program)))
            message = await call.read()
            while isinstance(message, clock_pb2.FollowResponse):
                clock.advance_to(message.time)
                if message.must_confirm:
                    await clock.wait_until_idle()
                    confirmation.worked |= clock.take_worked()
                    if (reports := take_new_reports()) is not None:
                        confirmation.reports.order = reports.number
                        confirmation.reports.count = reports.count
                    await call.write(clock_pb2.FollowRequest(confirmation=confirmation))
                message = await call.read()
                if isinstance(message, clock_pb2.FollowResponse):
                    # The world continues, so it has the confirmation.
                    confirmation = clock_pb2.Confirmation()
        except grpc.aio.AioRpcError as error:
            _LOG.warning("No connection to the clock: %s", error.details())
        except asyncio.InvalidStateError:
            # The library says this when the connection stopped before the program could confirm.
            _LOG.warning("The connection to the clock stopped during the work of the arm.")
        await asyncio.sleep(_RETRY_SECONDS)


class GrpcPlacesLink:
    """The places of the calculated world, behind the world link."""

    def __init__(self, channel: grpc.aio.Channel, answer_seconds: float = ANSWER_SECONDS) -> None:
        """Use the places of the run."""
        self._answer_seconds = answer_seconds
        self._places = world_pb2_grpc.WorldLinkStub(channel)
        self._moves = world_pb2_grpc.CalculatedMovesStub(channel)

    async def part_in(self, place: str) -> str | MoveFailure:
        """Return the name of the part in a place. It is empty when there is no part."""
        request = world_pb2.GetPlaceRequest(place=place)
        try:
            return (await self._places.GetPlace(request, timeout=self._answer_seconds)).part
        except grpc.aio.AioRpcError as error:
            return _problem(error)

    async def put_part(self, part: str, place: str) -> MoveFailure | None:
        """Put a part into a place immediately."""
        request = world_pb2.PutPartRequest(part=part, place=place)
        try:
            await self._moves.PutPart(request, timeout=self._answer_seconds)
        except grpc.aio.AioRpcError as error:
            return _problem(error)
        return None


class GrpcWorldLink:
    """The hardware of one arm, behind the world link."""

    def __init__(
        self, channel: grpc.aio.Channel, arm: str, answer_seconds: float = ANSWER_SECONDS
    ) -> None:
        """Use the hardware of the arm with this name."""
        self._answer_seconds = answer_seconds
        self._stub = world_pb2_grpc.ArmHardwareStub(channel)
        self._arm = arm

    async def move_joints(self, target: Joints, duration: float) -> Joints | MoveFailure:
        """Move the joints, and return their real positions at the end."""
        request = world_pb2.MoveJointsRequest(arm=self._arm, positions=target, duration=duration)
        try:
            response = await self._stub.MoveJoints(
                request, timeout=duration / _SLOWEST_WORLD + self._answer_seconds
            )
        except grpc.aio.AioRpcError as error:
            return _problem(error)
        return cast("Joints", tuple(response.positions))

    async def set_finger_force(self, force: float) -> MoveFailure | None:
        """Close the fingers with a positive force, or open them with a negative force."""
        request = world_pb2.SetFingerForceRequest(arm=self._arm, force=force)
        try:
            await self._stub.SetFingerForce(request, timeout=self._answer_seconds)
        except grpc.aio.AioRpcError as error:
            return _problem(error)
        return None

    async def part(self, name: str) -> PartPose | MoveFailure:
        """Read the real position of a part."""
        try:
            pose = await self._stub.GetPart(
                world_pb2.GetPartRequest(part=name), timeout=self._answer_seconds
            )
        except grpc.aio.AioRpcError as error:
            return _problem(error)
        return PartPose(pose.x, pose.y, pose.z, pose.turn, pose.height)


def _problem(error: grpc.aio.AioRpcError) -> MoveFailure:
    return MoveFailure(f"The world program did not do a request: {error.details()}")
