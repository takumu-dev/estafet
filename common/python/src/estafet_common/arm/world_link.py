"""The connection to the world program. See api/world/."""

from typing import cast

import grpc
from estafet_api import world_pb2, world_pb2_grpc

from estafet_common.arm.mover import PartPose
from estafet_common.arm.orders import FailureKind, MoveFailure
from estafet_common.arm_kinematics import Joints

# The longest time for an answer of the world program, in seconds of real time. A movement gets more
# time, because the 3D world can be slower than real time.
ANSWER_SECONDS = 10.0
_SLOWEST_WORLD = 1 / 3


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
    # The world program does not know a part of a different run.
    is_unknown = error.code() is grpc.StatusCode.NOT_FOUND
    return MoveFailure(
        FailureKind.NO_PART if is_unknown else FailureKind.FAULT,
        f"The world program did not do a request: {error.details()}",
    )
