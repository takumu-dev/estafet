"""The connection to the MQTT broker, which gives the messages to the fleet manager."""

import asyncio
import logging
from collections import Counter
from collections.abc import Callable
from dataclasses import dataclass

import aiomqtt
from estafet_common import RunClock
from estafet_common.mailbox import Mailbox

from estafet_trolvanti_v1.messages import (
    VERSION,
    ConnectionBody,
    ConnectionState,
    Header,
    Refusal,
    StateBody,
    encode,
    read_instant_actions,
    read_order,
    timestamp_of,
)
from estafet_trolvanti_v1.vehicle import Vehicle

_LOG = logging.getLogger("vehicle")
# The time between two tries to connect, in seconds of real time.
_RETRY_SECONDS = 1.0
# The longest time between two states, in seconds on the clock of the run.
_STATE_INTERVAL = 30.0


@dataclass(frozen=True, slots=True)
class Names:
    """The names in the topics and in the messages."""

    vendor: str
    vehicle: str
    # The program that gets the states.
    fleet_manager: str


class BrokerLink:
    """Gives the messages to the vehicle, and sends its states."""

    def __init__(
        self, address: tuple[str, int], names: Names, clock: RunClock, mailbox: Mailbox
    ) -> None:
        """Use the broker with this host and port, and the topics of the vehicle."""
        self._host, self._port = address
        self._names = names
        self._topic = f"vda5050/v3/{names.vendor}/{names.vehicle}"
        self._clock = clock
        self._mailbox = mailbox
        self._numbers = Counter[str]()
        self._states = asyncio.Queue[bytes]()
        self._is_known = asyncio.Event()

    def send_state(self, state: StateBody) -> None:
        """Send a state soon. The clock waits until the fleet manager has it."""
        self._mailbox.count_sent(self._names.fleet_manager)
        self._states.put_nowait(encode(self._header("state"), state))

    async def wait_until_known(self) -> None:
        """Wait for the first message of the fleet manager."""
        await self._is_known.wait()

    async def wait_until_sent(self) -> None:
        """Wait until the broker has all states."""
        await self._states.join()

    async def run(self, vehicle: Vehicle, on_connect: Callable[[], None]) -> None:
        """Do the messages for the vehicle. Connect again when the connection stops."""
        async with asyncio.TaskGroup() as tasks:
            tasks.create_task(self._repeat_state(vehicle))
            while True:
                try:
                    await self._follow(vehicle, on_connect)
                except aiomqtt.MqttError as error:
                    _LOG.warning("No connection to the broker: %s", error)
                await asyncio.sleep(_RETRY_SECONDS)

    async def _follow(self, vehicle: Vehicle, on_connect: Callable[[], None]) -> None:
        topic = f"{self._topic}/connection"
        # The broker sends this message when the vehicle is away without a goodbye.
        will = aiomqtt.Will(topic, self._connection("CONNECTION_BROKEN"), qos=1, retain=True)
        async with aiomqtt.Client(
            self._host, self._port, identifier=self._names.vehicle, will=will
        ) as client:
            await client.subscribe(
                [(f"{self._topic}/order", 0), (f"{self._topic}/instantActions", 0)]
            )
            await client.publish(topic, self._connection("ONLINE"), qos=1, retain=True)
            on_connect()
            sending = asyncio.create_task(self._send_states(client))
            try:
                async for message in client.messages:
                    await self._take(message, vehicle)
            except asyncio.CancelledError:
                await client.publish(topic, self._connection("OFFLINE"), qos=1, retain=True)
                raise
            finally:
                sending.cancel()

    async def _take(self, message: aiomqtt.Message, vehicle: Vehicle) -> None:
        # The clock stands still until the vehicle did the work of the message.
        with self._clock.hold():
            self._mailbox.count_received(self._names.fleet_manager)
            self._is_known.set()
            if message.topic.matches(f"{self._topic}/order"):
                order = read_order(message.payload)
                if isinstance(order, Refusal):
                    vehicle.refuse_message(order)
                else:
                    vehicle.take_order(order)
            else:
                actions = read_instant_actions(message.payload)
                if isinstance(actions, Refusal):
                    vehicle.refuse_message(actions)
                else:
                    await vehicle.take_actions(actions)

    async def _send_states(self, client: aiomqtt.Client) -> None:
        while True:
            state = await self._states.get()
            await client.publish(f"{self._topic}/state", state, qos=0)
            self._states.task_done()

    async def _repeat_state(self, vehicle: Vehicle) -> None:
        """Send the state also when nothing changes."""
        await self.wait_until_known()
        with self._clock.hold() as hold:
            while True:
                await hold.sleep(_STATE_INTERVAL)
                vehicle.report()

    def _connection(self, state: ConnectionState) -> bytes:
        return encode(self._header("connection"), ConnectionBody(connection_state=state))

    def _header(self, topic: str) -> Header:
        self._numbers[topic] += 1
        return Header(
            header_id=self._numbers[topic],
            timestamp=timestamp_of(self._clock.now),
            version=VERSION,
            manufacturer=self._names.vendor,
            serial_number=self._names.vehicle,
        )
