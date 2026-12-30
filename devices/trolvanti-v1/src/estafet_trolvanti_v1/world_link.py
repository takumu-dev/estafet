"""The connection to the world program. See api/world/."""

import asyncio

import grpc
from estafet_api import world_pb2, world_pb2_grpc

from estafet_trolvanti_v1.drivers import Steering, WheelReport
from estafet_trolvanti_v1.motion import Speed
from estafet_trolvanti_v1.trip import DriveFailure, Pose

# The longest time for an answer of the world program, in seconds of real time.
ANSWER_SECONDS = 10.0


class GrpcWorldLink:
    """The tray and the wheels of one vehicle, and the places of the calculated world."""

    def __init__(
        self, channel: grpc.aio.Channel, vehicle: str, answer_seconds: float = ANSWER_SECONDS
    ) -> None:
        """Use the hardware of the vehicle with this name."""
        self._vehicle = vehicle
        self._answer_seconds = answer_seconds
        self._places = world_pb2_grpc.WorldLinkStub(channel)
        self._moves = world_pb2_grpc.CalculatedMovesStub(channel)
        self._wheels = world_pb2_grpc.VehicleHardwareStub(channel)

    async def part_in(self, dock: str) -> str | DriveFailure | None:
        """Return the name of the part on the tray in a dock, or None when the tray is empty."""
        request = world_pb2.GetPlaceRequest(place=dock)
        try:
            response = await self._places.GetPlace(request, timeout=self._answer_seconds)
        except grpc.aio.AioRpcError as error:
            return _problem(error)
        return response.part or None

    async def put_part(self, part: str, place: str) -> DriveFailure | None:
        """Put a part into a place of the calculated world immediately."""
        request = world_pb2.PutPartRequest(part=part, place=place)
        try:
            await self._moves.PutPart(request, timeout=self._answer_seconds)
        except grpc.aio.AioRpcError as error:
            return _problem(error)
        return None

    async def delay_seconds(self) -> float | DriveFailure:
        """Return how many seconds longer the trip takes now. It is 0 when the trip can end."""
        request = world_pb2.GetDelayRequest(device=self._vehicle)
        try:
            return (await self._places.GetDelay(request, timeout=self._answer_seconds)).seconds
        except grpc.aio.AioRpcError as error:
            return _problem(error)

    async def follow(self, steering: Steering) -> DriveFailure | None:
        """Ask for a speed after each new report, until the steering has no more speed."""
        call = self._wheels.Drive()
        speed: Speed | DriveFailure | None = Speed(0.0, 0.0)
        try:
            while isinstance(speed, Speed):
                async with asyncio.timeout(self._answer_seconds):
                    await call.write(
                        world_pb2.DriveRequest(
                            vehicle=self._vehicle, speed=speed.forward, turn_speed=speed.turn
                        )
                    )
                    answer = await call.read()
                if not isinstance(answer, world_pb2.DriveResponse):
                    return DriveFailure("The world program ended the drive.")
                pose = Pose(answer.x, answer.y, answer.turn)
                speed = steering(WheelReport(answer.time, pose, answer.must_stop))
        except grpc.aio.AioRpcError as error:
            return _problem(error)
        except TimeoutError:
            return DriveFailure("The world program does not send the position.")
        except asyncio.InvalidStateError:
            # The library says this when the connection stopped before the command.
            return DriveFailure("The connection to the world program stopped.")
        finally:
            # The world stops the vehicle at the end of the call.
            call.cancel()
        return speed


def _problem(error: grpc.aio.AioRpcError) -> DriveFailure:
    return DriveFailure(f"The world program did not do a request: {error.details()}")
