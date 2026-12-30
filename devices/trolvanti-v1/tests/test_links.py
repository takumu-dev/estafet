"""The connections to the world program and to the broker."""

import asyncio
import json
from collections.abc import AsyncIterator
from dataclasses import dataclass, field
from typing import TYPE_CHECKING, Any, Self, cast, override

import aiomqtt
import grpc
import pytest
from estafet_api import world_pb2, world_pb2_grpc
from estafet_common import RunClock
from estafet_common.mailbox import Mailbox
from estafet_trolvanti_v1 import broker_link
from estafet_trolvanti_v1.broker_link import BrokerLink, Names
from estafet_trolvanti_v1.drivers import WheelReport
from estafet_trolvanti_v1.motion import Speed
from estafet_trolvanti_v1.trip import DriveFailure, Pose
from estafet_trolvanti_v1.vehicle import Vehicle
from estafet_trolvanti_v1.world_link import GrpcWorldLink

if TYPE_CHECKING:
    from conftest import FakeDriver, FakeTray, ReadExample


class FakeWorld(
    world_pb2_grpc.WorldLinkServicer,
    world_pb2_grpc.CalculatedMovesServicer,
    world_pb2_grpc.VehicleHardwareServicer,
):
    """The world program with one part, and a vehicle that goes one metre with each command."""

    def __init__(self) -> None:
        self.part_places = {"machining-dock-2": "B1"}
        self.commands: list[world_pb2.DriveRequest] = []
        self.poses = 100
        self.is_away = False

    @override
    async def GetPlace(
        self,
        request: world_pb2.GetPlaceRequest,
        context: grpc.aio.ServicerContext[world_pb2.GetPlaceRequest, world_pb2.GetPlaceResponse],
    ) -> world_pb2.GetPlaceResponse:
        if request.place == "nowhere":
            await context.abort(grpc.StatusCode.NOT_FOUND, "The place is unknown.")
        return world_pb2.GetPlaceResponse(part=self.part_places.get(request.place, ""))

    @override
    async def StartProcess(
        self,
        request: world_pb2.StartProcessRequest,
        context: grpc.aio.ServicerContext[
            world_pb2.StartProcessRequest, world_pb2.StartProcessResponse
        ],
    ) -> world_pb2.StartProcessResponse:
        raise NotImplementedError

    @override
    async def GetDelay(
        self,
        request: world_pb2.GetDelayRequest,
        context: grpc.aio.ServicerContext[world_pb2.GetDelayRequest, world_pb2.GetDelayResponse],
    ) -> world_pb2.GetDelayResponse:
        if self.is_away:
            await context.abort(grpc.StatusCode.UNAVAILABLE, "The world is away.")
        return world_pb2.GetDelayResponse(seconds=60.0 if request.device == "vehicle-2" else 0.0)

    @override
    async def ShowMachineState(
        self, _requests: object, _context: object
    ) -> world_pb2.ShowMachineStateResponse:
        raise NotImplementedError

    @override
    async def PutPart(
        self,
        request: world_pb2.PutPartRequest,
        context: grpc.aio.ServicerContext[world_pb2.PutPartRequest, world_pb2.PutPartResponse],
    ) -> world_pb2.PutPartResponse:
        if request.place in self.part_places:
            await context.abort(grpc.StatusCode.FAILED_PRECONDITION, "The place is full.")
        self.part_places = {request.place: request.part}
        return world_pb2.PutPartResponse()

    @override
    async def Drive(
        self,
        request_iterator: AsyncIterator[world_pb2.DriveRequest],
        context: grpc.aio.ServicerContext[world_pb2.DriveRequest, world_pb2.DriveResponse],
    ) -> AsyncIterator[world_pb2.DriveResponse]:
        async for request in request_iterator:
            self.commands.append(request)
            if len(self.commands) > self.poses:
                return
            number = len(self.commands)
            yield world_pb2.DriveResponse(time=number, x=number, turn=0.5, must_stop=number == 2)


@pytest.fixture
def world() -> FakeWorld:
    return FakeWorld()


@pytest.fixture
async def world_link(world: FakeWorld) -> AsyncIterator[GrpcWorldLink]:
    server = grpc.aio.server()
    world_pb2_grpc.add_WorldLinkServicer_to_server(world, server)
    world_pb2_grpc.add_CalculatedMovesServicer_to_server(world, server)
    world_pb2_grpc.add_VehicleHardwareServicer_to_server(world, server)
    port = server.add_insecure_port("127.0.0.1:0")
    await server.start()
    async with grpc.aio.insecure_channel(f"127.0.0.1:{port}") as channel:
        yield GrpcWorldLink(channel, "vehicle-2", answer_seconds=2.0)
    await server.stop(None)


async def test_the_tray_has_the_part_in_the_dock(world_link: GrpcWorldLink) -> None:
    assert await world_link.part_in("machining-dock-2") == "B1"
    assert await world_link.part_in("machining-dock-1") is None
    assert isinstance(await world_link.part_in("nowhere"), DriveFailure)


async def test_a_part_goes_only_to_an_empty_place(
    world: FakeWorld, world_link: GrpcWorldLink
) -> None:
    assert await world_link.put_part("B1", "vehicle-2") is None
    assert world.part_places == {"vehicle-2": "B1"}

    failure = await world_link.put_part("A1", "vehicle-2")

    assert isinstance(failure, DriveFailure)
    assert "The place is full." in failure.reason


async def test_the_world_says_how_much_longer_a_trip_takes(
    world: FakeWorld, world_link: GrpcWorldLink
) -> None:
    assert await world_link.delay_seconds() == 60.0

    world.is_away = True

    assert isinstance(await world_link.delay_seconds(), DriveFailure)


async def test_each_position_gives_the_next_speed(
    world: FakeWorld, world_link: GrpcWorldLink
) -> None:
    reports: list[WheelReport] = []

    def steer(report: WheelReport) -> Speed | None:
        reports.append(report)
        return Speed(0.5, 0.25) if len(reports) < 3 else None

    assert await world_link.follow(steer) is None

    assert reports == [
        WheelReport(number, Pose(number, 0.0, 0.5), must_stop=number == 2)
        for number in (1.0, 2.0, 3.0)
    ]
    assert [(item.vehicle, item.speed, item.turn_speed) for item in world.commands] == [
        ("vehicle-2", 0.0, 0.0),
        ("vehicle-2", 0.5, 0.25),
        ("vehicle-2", 0.5, 0.25),
    ]


async def test_a_drive_fails_when_the_world_ends_it(
    world: FakeWorld, world_link: GrpcWorldLink
) -> None:
    world.poses = 2

    failure = await world_link.follow(lambda _report: Speed(0.5, 0.0))

    assert failure == DriveFailure("The world program ended the drive.")


async def test_a_drive_ends_with_the_failure_of_the_steering(world_link: GrpcWorldLink) -> None:
    failure = DriveFailure("The vehicle left its path.")

    assert await world_link.follow(lambda _report: failure) == failure


@dataclass
class FakeBroker:
    """The messages of all connections. It takes the place of the MQTT client."""

    sent: list[tuple[str, dict[str, Any], int, bool]] = field(default_factory=list)
    will: aiomqtt.Will | None = None
    connections: int = 0
    failures: int = 0
    incoming: asyncio.Queue[aiomqtt.Message | None] = field(default_factory=asyncio.Queue)
    topics: list[str] = field(default_factory=list)

    def connect(self, _host: str, _port: int, *, identifier: str, will: aiomqtt.Will) -> Self:
        assert identifier == "vehicle-2"
        self.will = will
        return self

    async def __aenter__(self) -> Self:
        self.connections += 1
        if self.connections <= self.failures:
            message = "The broker is away."
            raise aiomqtt.MqttError(message)
        return self

    async def __aexit__(self, *_: object) -> None:
        pass

    async def subscribe(self, topics: list[tuple[str, int]]) -> None:
        self.topics = [topic for topic, _ in topics]

    async def publish(
        self, topic: str, payload: bytes, qos: int = 0, *, retain: bool = False
    ) -> None:
        self.sent.append((topic, json.loads(payload), qos, retain))

    @property
    async def messages(self) -> AsyncIterator[aiomqtt.Message]:
        while (message := await self.incoming.get()) is not None:
            yield message
        lost = "The connection stopped."
        raise aiomqtt.MqttError(lost)

    def send(self, topic: str, message: dict[str, Any]) -> None:
        payload = json.dumps(message).encode()
        self.incoming.put_nowait(
            aiomqtt.Message(
                f"{TOPIC}/{topic}", payload, qos=0, retain=False, mid=0, properties=None
            )
        )

    def states(self) -> list[dict[str, Any]]:
        return [message for topic, message, _, _ in self.sent if topic == f"{TOPIC}/state"]


TOPIC = "vda5050/v3/Trolvanti/vehicle-2"


@pytest.fixture
def broker(monkeypatch: pytest.MonkeyPatch) -> FakeBroker:
    broker = FakeBroker()
    monkeypatch.setattr(aiomqtt, "Client", broker.connect)
    monkeypatch.setattr(broker_link, "_RETRY_SECONDS", 0.01)
    return broker


@pytest.fixture
def mailbox() -> Mailbox:
    return Mailbox()


@pytest.fixture
async def link(
    broker: FakeBroker, clock: RunClock, mailbox: Mailbox, driver: FakeDriver, tray: FakeTray
) -> AsyncIterator[BrokerLink]:
    assert broker.connections == 0
    names = Names("Trolvanti", "vehicle-2", "fleet-1")
    link = BrokerLink(("vehicle-broker", 1883), names, clock, mailbox)
    vehicle = Vehicle(clock, driver, tray, "machining-dock-2", link.send_state)
    running = asyncio.create_task(link.run(vehicle, lambda: None))
    yield link
    running.cancel()
    await asyncio.wait([running])


async def _wait_for_states(broker: FakeBroker, count: int) -> None:
    async with asyncio.timeout(5):
        while len(broker.states()) < count:  # noqa: ASYNC110 - the broker has no event
            await asyncio.sleep(0.01)


async def test_a_vehicle_sends_no_state_before_the_fleet_manager_asks(
    link: BrokerLink, broker: FakeBroker, mailbox: Mailbox, example: ReadExample
) -> None:
    await asyncio.sleep(0.05)
    topic, message, qos, retain = broker.sent[0]
    assert (topic, qos, retain) == (f"{TOPIC}/connection", 1, True)
    assert message["connectionState"] == "ONLINE"
    assert broker.states() == []
    assert broker.topics == [f"{TOPIC}/order", f"{TOPIC}/instantActions"]

    broker.send("instantActions", example("state-request"))
    await _wait_for_states(broker, 1)
    await link.wait_until_known()

    assert broker.states()[0]["lastNodeId"] == "machining-dock-2"
    assert broker.states()[0]["headerId"] == 1
    assert mailbox.sent["fleet-1"] == 1
    await asyncio.wait_for(mailbox.wait_until_received({"fleet-1": 1}), 1)


@pytest.mark.usefixtures("link")
async def test_each_message_gets_a_state(
    broker: FakeBroker, driver: FakeDriver, example: ReadExample
) -> None:
    broker.send("order", example("order"))
    await _wait_for_states(broker, 1)
    assert broker.states()[-1]["driving"]

    broker.send("order", {"orderId": 3})
    broker.send("instantActions", {})
    await _wait_for_states(broker, 3)
    assert [error["errorType"] for error in broker.states()[-1]["errors"]] == [
        "VALIDATION_FAILURE",
        "VALIDATION_FAILURE",
    ]

    for _ in range(3):
        driver.go_on.put_nowait(None)
    await _wait_for_states(broker, 6)
    broker.send("instantActions", example("trigger"))
    await _wait_for_states(broker, 7)
    assert broker.states()[-1]["actionStates"][0]["actionStatus"] == "FINISHED"


@pytest.mark.usefixtures("link")
async def test_the_state_comes_again_when_nothing_changes(
    broker: FakeBroker, clock: RunClock, example: ReadExample
) -> None:
    broker.send("instantActions", example("state-request"))
    await _wait_for_states(broker, 1)

    clock.advance_to(clock.now + 30.0)

    await _wait_for_states(broker, 2)
    assert broker.states()[1]["timestamp"] == "1970-01-01T00:00:35.000Z"


@pytest.mark.usefixtures("link")
async def test_the_vehicle_connects_again(broker: FakeBroker, example: ReadExample) -> None:
    await asyncio.sleep(0.05)
    broker.failures = broker.connections + 2

    broker.incoming.put_nowait(None)
    broker.send("instantActions", example("state-request"))
    await _wait_for_states(broker, 1)

    online = [message for _, message, _, retain in broker.sent if retain]
    assert [message["connectionState"] for message in online] == ["ONLINE", "ONLINE"]
    assert broker.connections == 4
    assert broker.will is not None
    assert json.loads(cast("bytes", broker.will.payload))["connectionState"] == "CONNECTION_BROKEN"


async def test_the_vehicle_says_goodbye(
    broker: FakeBroker, clock: RunClock, vehicle: Vehicle
) -> None:
    names = Names("Trolvanti", "vehicle-2", "fleet-1")
    link = BrokerLink(("vehicle-broker", 1883), names, clock, Mailbox())
    connected = asyncio.Event()
    running = asyncio.create_task(link.run(vehicle, connected.set))
    await connected.wait()

    running.cancel()
    await asyncio.wait([running])

    assert broker.sent[-1][1]["connectionState"] == "OFFLINE"
