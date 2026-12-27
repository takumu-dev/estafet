"""The gRPC services of the world program. See api/clock/ and api/world/."""

import math
from collections.abc import AsyncIterator, Collection
from typing import Never, cast

import grpc
from estafet_api import clock_pb2, clock_pb2_grpc, world_pb2, world_pb2_grpc
from estafet_common import RunClock
from estafet_common.arm_kinematics import JOINT_NAMES, Joints

from estafet_world.calculated import CalculatedWorld
from estafet_world.processes import Places, Processes
from estafet_world.refusals import (
    ArmIsMoving,
    MachineIsEmpty,
    PlaceIsFull,
    Refusal,
    UnknownName,
)
from estafet_world.steps import Confirmation, OrderReports, SteppedClock
from estafet_world.world import World

# How often the clock service sends the time, in seconds.
CLOCK_INTERVAL = 0.1
_MIN_DURATION = 0.1


type _FollowContext = grpc.aio.ServicerContext[clock_pb2.FollowRequest, clock_pb2.FollowResponse]


async def _read_name(
    requests: AsyncIterator[clock_pb2.FollowRequest], context: _FollowContext
) -> str:
    """Read the first message, which has the name of the program."""
    first = await anext(requests, clock_pb2.FollowRequest())
    if not first.HasField("join"):
        await context.abort(
            grpc.StatusCode.INVALID_ARGUMENT, "The first message must have the program."
        )
    return first.join.program


async def _refuse_program(context: _FollowContext, name: str) -> Never:
    await context.abort(grpc.StatusCode.NOT_FOUND, f"The run has no program {name!r}.")


class ClockService(clock_pb2_grpc.ClockServicer):
    """Sends the time of the 3D world. It does not wait for the programs."""

    def __init__(self, clock: RunClock, programs: Collection[str]) -> None:
        """Use the clock of the simulation, and know the programs of the run."""
        self._clock = clock
        self._programs = programs

    async def Follow(
        self, request_iterator: AsyncIterator[clock_pb2.FollowRequest], context: _FollowContext
    ) -> AsyncIterator[clock_pb2.FollowResponse]:
        """Send the time now, and then after each interval."""
        name = await _read_name(request_iterator, context)
        if name not in self._programs:
            await _refuse_program(context, name)
        while True:
            now = self._clock.now
            yield clock_pb2.FollowResponse(time=now)
            await self._clock.wait_until(now + CLOCK_INTERVAL)


class SteppedClockService(clock_pb2_grpc.ClockServicer):
    """Sends each step of the calculated world, and gets the confirmations."""

    def __init__(self, clock: SteppedClock) -> None:
        """Use the clock that waits for the programs."""
        self._clock = clock

    async def Follow(
        self, request_iterator: AsyncIterator[clock_pb2.FollowRequest], context: _FollowContext
    ) -> AsyncIterator[clock_pb2.FollowResponse]:
        """Send each time to one program, and wait for its confirmation."""
        name = await _read_name(request_iterator, context)
        follower = self._clock.follower(name)
        if follower is None:
            await _refuse_program(context, name)
        while True:
            question = await follower.next_question()
            yield clock_pb2.FollowResponse(
                time=question.time,
                must_confirm=True,
                reports=[
                    clock_pb2.OrderReports(order=entry.order, count=entry.count)
                    for entry in question.reports
                ],
                messages=[
                    clock_pb2.MessageCount(program=program, count=count)
                    for program, count in question.messages.items()
                ],
            )
            answer = await anext(request_iterator, None)
            if answer is None:
                return
            message = answer.confirmation
            follower.confirm(
                Confirmation(
                    message.worked,
                    tuple(OrderReports(entry.order, entry.count) for entry in message.reports),
                    {entry.program: entry.count for entry in message.messages},
                )
            )


async def _refuse[Request, Response](
    context: grpc.aio.ServicerContext[Request, Response], reason: Refusal
) -> Never:
    match reason:
        case UnknownName(kind, name):
            await context.abort(grpc.StatusCode.NOT_FOUND, f"The run has no {kind} {name!r}.")
        case ArmIsMoving(arm):
            text = f"The arm {arm} moves."
        case PlaceIsFull(place, part):
            text = f"The part {part} is in the place {place}."
        case MachineIsEmpty(machine):
            text = f"The machine {machine} has no part."
    await context.abort(grpc.StatusCode.FAILED_PRECONDITION, text)


class WorldLinkService(world_pb2_grpc.WorldLinkServicer):
    """What all device programs need from the world."""

    def __init__(self, places: Places, processes: Processes) -> None:
        """Use the places of one of the two worlds."""
        self._places = places
        self._processes = processes

    async def GetPlace(
        self,
        request: world_pb2.GetPlaceRequest,
        context: grpc.aio.ServicerContext[world_pb2.GetPlaceRequest, world_pb2.GetPlaceResponse],
    ) -> world_pb2.GetPlaceResponse:
        """Return the part that stands in a place."""
        part = self._places.part_in_place(request.place)
        if isinstance(part, UnknownName):
            await _refuse(context, part)
        return world_pb2.GetPlaceResponse(part=part or "")

    async def StartProcess(
        self,
        request: world_pb2.StartProcessRequest,
        context: grpc.aio.ServicerContext[
            world_pb2.StartProcessRequest, world_pb2.StartProcessResponse
        ],
    ) -> world_pb2.StartProcessResponse:
        """Start the next step of the part in a machine."""
        problem = self._processes.start(request.machine, request.order)
        if isinstance(problem, UnknownName | MachineIsEmpty):
            await _refuse(context, problem)
        return world_pb2.StartProcessResponse(
            extra_seconds=problem.extra_seconds, rejected=problem.rejected
        )


class CalculatedMovesService(world_pb2_grpc.CalculatedMovesServicer):
    """The movements of parts in the calculated world."""

    def __init__(self, world: CalculatedWorld) -> None:
        """Use the functions of the world."""
        self._world = world

    async def PutPart(
        self,
        request: world_pb2.PutPartRequest,
        context: grpc.aio.ServicerContext[world_pb2.PutPartRequest, world_pb2.PutPartResponse],
    ) -> world_pb2.PutPartResponse:
        """Put a part into a place."""
        problem = self._world.put_part(request.part, request.place)
        if problem is not None:
            await _refuse(context, problem)
        return world_pb2.PutPartResponse()


class ArmHardwareService(world_pb2_grpc.ArmHardwareServicer):
    """The arms of the 3D world."""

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
