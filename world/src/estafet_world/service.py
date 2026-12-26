"""The gRPC services of the world program. See api/clock/ and api/world/."""

import math
from collections.abc import AsyncIterator
from typing import Never, cast

import grpc
from estafet_api import clock_pb2, clock_pb2_grpc, world_pb2, world_pb2_grpc
from estafet_common import RunClock
from estafet_common.arm_kinematics import JOINT_NAMES, Joints

from estafet_world.world import ArmIsMoving, UnknownName, World

# How often the clock service sends the time, in seconds.
CLOCK_INTERVAL = 0.1
_MIN_DURATION = 0.1


class ClockService(clock_pb2_grpc.ClockServicer):
    """Sends the time of the run."""

    def __init__(self, clock: RunClock) -> None:
        """Use the clock of the simulation."""
        self._clock = clock

    async def Watch(
        self,
        request: clock_pb2.WatchRequest,  # noqa: ARG002 - gRPC gives this
        context: grpc.aio.ServicerContext[  # noqa: ARG002 - gRPC gives this
            clock_pb2.WatchRequest, clock_pb2.WatchResponse
        ],
    ) -> AsyncIterator[clock_pb2.WatchResponse]:
        """Send the time now, and then after each interval."""
        while True:
            now = self._clock.now
            yield clock_pb2.WatchResponse(time=now)
            await self._clock.wait_until(now + CLOCK_INTERVAL)


async def _refuse[Request, Response](
    context: grpc.aio.ServicerContext[Request, Response], reason: UnknownName | ArmIsMoving
) -> Never:
    match reason:
        case UnknownName(kind, name):
            await context.abort(grpc.StatusCode.NOT_FOUND, f"The run has no {kind} {name!r}.")
        case ArmIsMoving(arm):
            await context.abort(grpc.StatusCode.FAILED_PRECONDITION, f"The arm {arm} moves.")


class WorldLinkService(world_pb2_grpc.WorldLinkServicer):
    """The private connection of the device programs."""

    def __init__(self, world: World) -> None:
        """Use the functions of the world."""
        self._world = world

    async def MoveJoints(
        self,
        request: world_pb2.MoveJointsRequest,
        context: grpc.aio.ServicerContext[
            world_pb2.MoveJointsRequest, world_pb2.MoveJointsResponse
        ],
    ) -> world_pb2.MoveJointsResponse:
        """Move the joints of an arm."""
        values = tuple(request.positions)
        if len(values) != len(JOINT_NAMES) or not all(map(math.isfinite, values)):
            await context.abort(
                grpc.StatusCode.INVALID_ARGUMENT, f"An arm needs {len(JOINT_NAMES)} positions."
            )
        if not _MIN_DURATION <= request.duration < math.inf:
            await context.abort(
                grpc.StatusCode.INVALID_ARGUMENT,
                f"A movement takes a minimum of {_MIN_DURATION} seconds.",
            )
        result = await self._world.move_joints(
            request.arm, cast("Joints", values), request.duration
        )
        if isinstance(result, UnknownName | ArmIsMoving):
            await _refuse(context, result)
        return world_pb2.MoveJointsResponse(positions=result)

    async def SetFingerForce(
        self,
        request: world_pb2.SetFingerForceRequest,
        context: grpc.aio.ServicerContext[
            world_pb2.SetFingerForceRequest, world_pb2.SetFingerForceResponse
        ],
    ) -> world_pb2.SetFingerForceResponse:
        """Set the force of the fingers of an arm."""
        if not math.isfinite(request.force):
            await context.abort(grpc.StatusCode.INVALID_ARGUMENT, "The force is not a number.")
        problem = self._world.set_finger_force(request.arm, request.force)
        if problem is not None:
            await _refuse(context, problem)
        return world_pb2.SetFingerForceResponse()

    async def GetPart(
        self,
        request: world_pb2.GetPartRequest,
        context: grpc.aio.ServicerContext[world_pb2.GetPartRequest, world_pb2.GetPartResponse],
    ) -> world_pb2.GetPartResponse:
        """Return the real position of a part."""
        result = self._world.part(request.part)
        if isinstance(result, UnknownName):
            await _refuse(context, result)
        part, pose = result
        return world_pb2.GetPartResponse(
            x=pose.x, y=pose.y, z=pose.z, turn=pose.turn, height=part.height
        )

    async def GetPlace(
        self,
        request: world_pb2.GetPlaceRequest,
        context: grpc.aio.ServicerContext[world_pb2.GetPlaceRequest, world_pb2.GetPlaceResponse],
    ) -> world_pb2.GetPlaceResponse:
        """Return the part that stands in a place."""
        part = self._world.part_in_place(request.place)
        if isinstance(part, UnknownName):
            await _refuse(context, part)
        return world_pb2.GetPlaceResponse(part="" if part is None else part.name)
