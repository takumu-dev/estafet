"""The arm program uses api/world/world.proto correctly."""

import asyncio
from collections.abc import AsyncIterator

import grpc
import pytest
from estafet_api import world_pb2, world_pb2_grpc
from estafet_common.arm.mover import PartPose
from estafet_common.arm.orders import FailureKind, MoveFailure
from estafet_common.arm.world_link import GrpcPlacesLink, GrpcWorldLink
from estafet_common.clock_link import open_channel

JOINTS = (0.1, 0.2, 0.3, 0.4, 0.5)


class FakeWorld(
    world_pb2_grpc.ArmHardwareServicer,
    world_pb2_grpc.WorldLinkServicer,
    world_pb2_grpc.CalculatedMovesServicer,
):
    """A world program with fixed answers. It writes down each request."""

    def __init__(self) -> None:
        self.requests: list[object] = []
        # While this event is not set, no request gets an answer.
        self.answers = asyncio.Event()
        self.answers.set()

    async def MoveJoints(
        self, request: world_pb2.MoveJointsRequest, _context: object
    ) -> world_pb2.MoveJointsResponse:
        self.requests.append(request)
        await self.answers.wait()
        return world_pb2.MoveJointsResponse(positions=JOINTS)

    async def SetFingerForce(
        self, request: world_pb2.SetFingerForceRequest, _context: object
    ) -> world_pb2.SetFingerForceResponse:
        self.requests.append(request)
        await self.answers.wait()
        return world_pb2.SetFingerForceResponse()

    async def GetPart(
        self,
        request: world_pb2.GetPartRequest,
        context: grpc.aio.ServicerContext[world_pb2.GetPartRequest, world_pb2.GetPartResponse],
    ) -> world_pb2.GetPartResponse:
        await self.answers.wait()
        if request.part != "B1":
            await context.abort(grpc.StatusCode.NOT_FOUND, "The part is unknown.")
        return world_pb2.GetPartResponse(x=1, y=2, z=3, turn=4, height=5)

    async def GetPlace(
        self, request: world_pb2.GetPlaceRequest, _context: object
    ) -> world_pb2.GetPlaceResponse:
        await self.answers.wait()
        return world_pb2.GetPlaceResponse(part="B1" if request.place == "waiting-1" else "")

    async def StartProcess(
        self, _request: world_pb2.StartProcessRequest, _context: object
    ) -> world_pb2.StartProcessResponse:
        # An arm does not process a part.
        raise NotImplementedError

    async def GetDelay(
        self, _request: world_pb2.GetDelayRequest, _context: object
    ) -> world_pb2.GetDelayResponse:
        # Nobody makes an arm slow.
        raise NotImplementedError

    async def ShowMachineState(
        self, _requests: object, _context: object
    ) -> world_pb2.ShowMachineStateResponse:
        # An arm has no signal light.
        raise NotImplementedError

    async def PutPart(
        self,
        request: world_pb2.PutPartRequest,
        context: grpc.aio.ServicerContext[world_pb2.PutPartRequest, world_pb2.PutPartResponse],
    ) -> world_pb2.PutPartResponse:
        self.requests.append(request)
        if request.place == "waiting-2":
            await context.abort(grpc.StatusCode.FAILED_PRECONDITION, "The place is full.")
        return world_pb2.PutPartResponse()


@pytest.fixture
def world() -> FakeWorld:
    return FakeWorld()


@pytest.fixture
async def channel(world: FakeWorld) -> AsyncIterator[grpc.aio.Channel]:
    server = grpc.aio.server()
    world_pb2_grpc.add_WorldLinkServicer_to_server(world, server)
    world_pb2_grpc.add_ArmHardwareServicer_to_server(world, server)
    world_pb2_grpc.add_CalculatedMovesServicer_to_server(world, server)
    port = server.add_insecure_port("127.0.0.1:0")
    await server.start()
    async with open_channel(f"127.0.0.1:{port}") as channel:
        yield channel
    await server.stop(None)


async def test_the_hardware_gets_the_commands_of_its_arm(
    world: FakeWorld, channel: grpc.aio.Channel
) -> None:
    link = GrpcWorldLink(channel, "arm-2")

    assert await link.move_joints(JOINTS, 1.5) == JOINTS
    assert await link.set_finger_force(60.0) is None
    assert await link.part("B1") == PartPose(1, 2, 3, 4, 5)

    assert world.requests == [
        world_pb2.MoveJointsRequest(arm="arm-2", positions=JOINTS, duration=1.5),
        world_pb2.SetFingerForceRequest(arm="arm-2", force=60.0),
    ]


async def test_a_refusal_of_the_world_program_gives_the_reason(channel: grpc.aio.Channel) -> None:
    failure = await GrpcWorldLink(channel, "arm-2").part("X9")

    assert failure == MoveFailure(
        FailureKind.NO_PART, "The world program did not do a request: The part is unknown."
    )


async def test_the_arm_does_not_wait_forever_for_the_world_program(
    world: FakeWorld, channel: grpc.aio.Channel
) -> None:
    world.answers.clear()
    link = GrpcWorldLink(channel, "arm-2", answer_seconds=0.05)

    async with asyncio.timeout(5):
        answers = [
            await link.move_joints(JOINTS, 0.01),
            await link.set_finger_force(60.0),
            await link.part("B1"),
        ]

    assert all(isinstance(answer, MoveFailure) for answer in answers)


async def test_the_places_of_the_calculated_world_can_be_read_and_changed(
    world: FakeWorld, channel: grpc.aio.Channel
) -> None:
    link = GrpcPlacesLink(channel, answer_seconds=5)

    assert await link.part_in("waiting-1") == "B1"
    assert await link.part_in("waiting-2") == ""
    assert await link.put_part("B1", "inspection-1") is None
    assert await link.put_part("B1", "waiting-2") == MoveFailure(
        FailureKind.FAULT, "The world program did not do a request: The place is full."
    )
    assert world.requests[0] == world_pb2.PutPartRequest(part="B1", place="inspection-1")
