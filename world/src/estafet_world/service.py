"""The gRPC services of the world program. See api/clock/ and api/world/."""

import asyncio
import math
from collections.abc import AsyncIterator, Collection, Mapping
from types import MappingProxyType
from typing import Never, cast

import grpc
from estafet_api import clock_pb2, clock_pb2_grpc, world_pb2, world_pb2_grpc
from estafet_common import RunClock
from estafet_common.arm_kinematics import JOINT_NAMES, Joints
from estafet_common.storage_axes import AxisPositions

from estafet_world.calculated import CalculatedWorld
from estafet_world.delays import Delays
from estafet_world.machines import Machines, MachineState
from estafet_world.processes import Places, Processes
from estafet_world.refusals import (
    MachineIsEmpty,
    PlaceIsFull,
    Refusal,
    RobotIsMoving,
    UnknownName,
)
from estafet_world.steps import Confirmation, OrderReports, SteppedClock
from estafet_world.storage_hardware import StorageHardware
from estafet_world.world import World

# How often the clock service sends the time, in seconds.
CLOCK_INTERVAL = 0.1
_MIN_DURATION = 0.1
# How often a vehicle that drives gets its position, in seconds.
_POSE_INTERVAL = 0.02
# After this time without a message, a machine has no program, in seconds of real time.
_SILENT_SECONDS = 5.0
_MACHINE_STATES: Mapping[int, MachineState] = MappingProxyType(
    {
        world_pb2.MACHINE_STATE_WAITS: MachineState.WAITS,
        world_pb2.MACHINE_STATE_WORKS: MachineState.WORKS,
        world_pb2.MACHINE_STATE_ERROR: MachineState.ERROR,
    }
)


type _FollowContext = grpc.aio.ServicerContext[clock_pb2.FollowRequest, clock_pb2.FollowResponse]
type _SilentContext = grpc.aio.ServicerContext[
    clock_pb2.ListSilentDevicesRequest, clock_pb2.ListSilentDevicesResponse
]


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

    async def ListSilentDevices(
        self,
        request: clock_pb2.ListSilentDevicesRequest,  # noqa: ARG002 - it is empty
        context: _SilentContext,  # noqa: ARG002 - no refusal is possible
    ) -> clock_pb2.ListSilentDevicesResponse:
        """Return no device, because nobody can stop the clock."""
        return clock_pb2.ListSilentDevicesResponse()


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
        with follower.connection():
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

    async def ListSilentDevices(
        self,
        request: clock_pb2.ListSilentDevicesRequest,  # noqa: ARG002 - it is empty
        context: _SilentContext,  # noqa: ARG002 - no refusal is possible
    ) -> clock_pb2.ListSilentDevicesResponse:
        """Return the devices that stop the clock."""
        return clock_pb2.ListSilentDevicesResponse(devices=self._clock.silent_devices)


async def _refuse[Request, Response](
    context: grpc.aio.ServicerContext[Request, Response], reason: Refusal
) -> Never:
    match reason:
        case UnknownName(kind, name):
            await context.abort(grpc.StatusCode.NOT_FOUND, f"The run has no {kind} {name!r}.")
        case RobotIsMoving(kind, name):
            text = f"The {kind} {name} moves."
        case PlaceIsFull(place, part):
            text = f"The part {part} is in the place {place}."
        case MachineIsEmpty(machine):
            text = f"The machine {machine} has no part."
    await context.abort(grpc.StatusCode.FAILED_PRECONDITION, text)


async def _check_duration[Request, Response](
    duration: float, context: grpc.aio.ServicerContext[Request, Response]
) -> None:
    if not _MIN_DURATION <= duration < math.inf:
        await context.abort(
            grpc.StatusCode.INVALID_ARGUMENT,
            f"A movement takes a minimum of {_MIN_DURATION} seconds.",
        )


async def _read_state(
    request: world_pb2.ShowMachineStateRequest,
    context: grpc.aio.ServicerContext[
        world_pb2.ShowMachineStateRequest, world_pb2.ShowMachineStateResponse
    ],
) -> MachineState:
    """Return the state that a machine must show."""
    state = _MACHINE_STATES.get(request.state)
    if state is None:
        await context.abort(
            grpc.StatusCode.INVALID_ARGUMENT, "A machine waits, works or has an error."
        )
    return state


class WorldLinkService(world_pb2_grpc.WorldLinkServicer):
    """What all device programs need from the world."""

    def __init__(
        self,
        places: Places,
        processes: Processes,
        machines: Machines,
        delays: Delays,
        *,
        silent_seconds: float = _SILENT_SECONDS,
    ) -> None:
        """Use the places and the machines of one of the two worlds."""
        self._silent_seconds = silent_seconds
        self._places = places
        self._processes = processes
        self._machines = machines
        self._delays = delays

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

    async def GetDelay(
        self,
        request: world_pb2.GetDelayRequest,
        context: grpc.aio.ServicerContext[world_pb2.GetDelayRequest, world_pb2.GetDelayResponse],
    ) -> world_pb2.GetDelayResponse:
        """Return how much longer the work of a device takes."""
        seconds = self._delays.start_or_continue(request.device)
        if isinstance(seconds, UnknownName):
            await _refuse(context, seconds)
        return world_pb2.GetDelayResponse(seconds=seconds)

    async def ShowMachineState(
        self,
        request_iterator: AsyncIterator[world_pb2.ShowMachineStateRequest],
        context: grpc.aio.ServicerContext[
            world_pb2.ShowMachineStateRequest, world_pb2.ShowMachineStateResponse
        ],
    ) -> world_pb2.ShowMachineStateResponse:
        """Show each state of a machine until its program ends the call or is lost."""
        first = await anext(request_iterator, world_pb2.ShowMachineStateRequest())
        # A call that is not valid must not take the control from the program of the machine.
        state = await _read_state(first, context)
        control = self._machines.take(first.machine)
        if isinstance(control, UnknownName):
            await _refuse(context, control)
        try:
            while True:
                control.show(state)
                # A program that stands still does not always close its connection.
                async with asyncio.timeout(self._silent_seconds):
                    request = await anext(request_iterator, None)
                if request is None:
                    return world_pb2.ShowMachineStateResponse()
                state = await _read_state(request, context)
        except TimeoutError:
            await context.abort(
                grpc.StatusCode.DEADLINE_EXCEEDED, "The program of the machine is silent."
            )
        finally:
            control.release()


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
        await _check_duration(request.duration, context)
        result = await self._world.move_joints(
            request.arm, cast("Joints", values), request.duration
        )
        if isinstance(result, UnknownName | RobotIsMoving):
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


def _axes_message(positions: AxisPositions) -> world_pb2.AxisPositions:
    return world_pb2.AxisPositions(
        along=positions.along, height=positions.height, reach=positions.reach
    )


class StorageHardwareService(world_pb2_grpc.StorageHardwareServicer):
    """The storage robots of the 3D world."""

    def __init__(self, hardware: StorageHardware) -> None:
        """Use the storage robots of the run."""
        self._hardware = hardware

    async def GetAxes(
        self,
        request: world_pb2.GetAxesRequest,
        context: grpc.aio.ServicerContext[world_pb2.GetAxesRequest, world_pb2.GetAxesResponse],
    ) -> world_pb2.GetAxesResponse:
        """Return the real positions of the axes."""
        result = self._hardware.positions(request.robot)
        if isinstance(result, UnknownName):
            await _refuse(context, result)
        return world_pb2.GetAxesResponse(positions=_axes_message(result))

    async def MoveAxes(
        self,
        request: world_pb2.MoveAxesRequest,
        context: grpc.aio.ServicerContext[world_pb2.MoveAxesRequest, world_pb2.MoveAxesResponse],
    ) -> world_pb2.MoveAxesResponse:
        """Move the axes of a storage robot."""
        target = AxisPositions(request.target.along, request.target.height, request.target.reach)
        if not request.HasField("target") or not all(map(math.isfinite, target)):
            await context.abort(
                grpc.StatusCode.INVALID_ARGUMENT, "A storage robot needs a position for each axis."
            )
        await _check_duration(request.duration, context)
        result = await self._hardware.move(request.robot, target, request.duration)
        if isinstance(result, UnknownName | RobotIsMoving):
            await _refuse(context, result)
        return world_pb2.MoveAxesResponse(positions=_axes_message(result))


type _DriveContext = grpc.aio.ServicerContext[world_pb2.DriveRequest, world_pb2.DriveResponse]


class VehicleHardwareService(world_pb2_grpc.VehicleHardwareServicer):
    """The vehicles of the 3D world."""

    def __init__(self, world: World, delays: Delays) -> None:
        """Use the functions of the world, and know which vehicle must stop."""
        self._world = world
        self._delays = delays

    async def Drive(
        self, request_iterator: AsyncIterator[world_pb2.DriveRequest], context: _DriveContext
    ) -> AsyncIterator[world_pb2.DriveResponse]:
        """Let a vehicle drive, and send its position until the client has no more commands."""
        first = await anext(request_iterator, world_pb2.DriveRequest())
        vehicle = first.vehicle
        if (problem := self._world.set_vehicle_speed(vehicle, 0.0, 0.0)) is not None:
            await _refuse(context, problem)
        commands = asyncio.create_task(self._follow(vehicle, first, request_iterator))
        try:
            while not commands.done():
                pose = self._world.vehicle(vehicle)
                delay = self._delays.start_or_continue(vehicle)
                if isinstance(pose, UnknownName):
                    await _refuse(context, pose)
                if isinstance(delay, UnknownName):
                    await _refuse(context, delay)
                yield world_pb2.DriveResponse(
                    time=self._world.clock.now,
                    x=pose.x,
                    y=pose.y,
                    turn=pose.turn,
                    must_stop=delay > 0,
                )
                await self._world.clock.sleep(_POSE_INTERVAL)
            if not commands.result():
                await context.abort(grpc.StatusCode.INVALID_ARGUMENT, "A speed is not a number.")
        finally:
            commands.cancel()
            self._world.set_vehicle_speed(vehicle, 0.0, 0.0)

    async def _follow(
        self,
        vehicle: str,
        first: world_pb2.DriveRequest,
        requests: AsyncIterator[world_pb2.DriveRequest],
    ) -> bool:
        """Do each command. Return False when one of them is not valid."""
        request: world_pb2.DriveRequest | None = first
        while request is not None:
            if not (math.isfinite(request.speed) and math.isfinite(request.turn_speed)):
                return False
            self._world.set_vehicle_speed(vehicle, request.speed, request.turn_speed)
            request = await anext(requests, None)
        return True
