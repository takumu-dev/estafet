"""The CNC obeys api/cnc-opcua/README.md and the rules that are the same for all devices."""

import asyncio
import json
from collections.abc import AsyncIterator
from dataclasses import dataclass, field, replace
from pathlib import Path
from typing import Any

import pytest
from asyncua import ua
from asyncua.client.client import Client
from asyncua.common.methods import call_method_with_variants
from asyncua.common.node import Node
from asyncua.ua.ua_json import JsonContext, JsonDecoder
from estafet_common import RunClock
from estafet_common.clock_link import OrderReports
from estafet_frasmark_m5.jobs import Jobs, Unavailable
from estafet_frasmark_m5.machine_server import Identity, MachineServer

EXAMPLES = Path(__file__).parents[3] / "api/cnc-opcua/examples"
# mypy cannot know the types that the library makes from the official definitions.
TYPES: Any = ua

JOBS = "http://opcfoundation.org/UA/Machinery/Jobs/"
JOB_CONTROL = "http://opcfoundation.org/UA/ISA95-JOBCONTROL_V2/"
MACHINERY = "http://opcfoundation.org/UA/Machinery/"
MACHINE_TOOL = "http://opcfoundation.org/UA/MachineTool/"
DEVICES = "http://opcfoundation.org/UA/DI/"
BASE = "http://opcfoundation.org/UA/"

NO_ERROR = 1
BUSY = 1 << 4 | 1 << 33
NO_PART = 1 << 4 | 1 << 34
UNKNOWN_PROGRAM = 1 << 4 | 1 << 35
UNAVAILABLE = 1 << 4 | 1 << 36
INVALID = 1 << 32


@dataclass
class FakePlace:
    """The place for a part in the machine."""

    part_name: str | Unavailable = "B1"
    extra_seconds: float | Unavailable = 0.0
    looks: int = 0
    started: list[int] = field(default_factory=list)
    # The answers for the end of the work. After them, the work can end.
    delays: list[float | Unavailable] = field(default_factory=list)

    async def part(self) -> str | Unavailable:
        self.looks += 1
        return self.part_name

    async def start_step(self, order: int) -> float | Unavailable:
        self.started.append(order)
        return self.extra_seconds

    async def delay_seconds(self) -> float | Unavailable:
        return self.delays.pop(0) if self.delays else 0.0


class Machine:
    """What a client sees. It finds each object by its browse path."""

    def __init__(self, client: Client, node: Node, namespaces: dict[str, int]) -> None:
        self.client = client
        self.node = node
        self.namespaces = namespaces

    async def find(self, *path: tuple[str, str]) -> Node:
        names = [f"{self.namespaces[namespace]}:{name}" for namespace, name in path]
        return await self.node.get_child_from_string("/".join(names))

    async def management(self, *path: tuple[str, str]) -> Node:
        blocks = (MACHINERY, "MachineryBuildingBlocks")
        return await self.find(blocks, (JOBS, "JobManagement"), *path)

    async def start(self, order: Any) -> int:  # noqa: ANN401 - see TYPES
        control = await self.management((JOBS, "JobOrderControl"))
        method = await self.management((JOBS, "JobOrderControl"), (JOB_CONTROL, "StoreAndStart"))
        texts = ua.Variant.array(ua.VariantType.LocalizedText, [])
        message = ua.Variant(order, ua.VariantType.ExtensionObject)
        [status] = await call_method_with_variants(control, method.nodeid, [message, texts])
        assert isinstance(status.Value, int)
        return status.Value

    async def responses(self) -> Node:
        return await self.management(
            (JOBS, "JobOrderResults"), (JOB_CONTROL, "JobOrderResponseList")
        )

    async def last(self) -> Any:  # noqa: ANN401 - see TYPES
        return (await (await self.responses()).read_value())[-1]


class Changes:
    """The states that a client gets from its subscription."""

    def __init__(self) -> None:
        self.queue: asyncio.Queue[Any] = asyncio.Queue()

    def datachange_notification(self, _node: object, value: object, _data: object) -> None:
        self.queue.put_nowait(value)

    async def next(self) -> Any:  # noqa: ANN401 - see TYPES
        return await asyncio.wait_for(self.queue.get(), 5)


@pytest.fixture
def clock() -> RunClock:
    clock = RunClock()
    clock.advance_to(5.0)
    return clock


@pytest.fixture
def place() -> FakePlace:
    return FakePlace()


@pytest.fixture
async def server(unused_tcp_port: int) -> AsyncIterator[tuple[MachineServer, str]]:
    url = f"opc.tcp://127.0.0.1:{unused_tcp_port}"
    server = await MachineServer.create(Identity("cnc-1", "Frasmark", "M5"), url)
    yield server, url
    await server.stop()


@pytest.fixture
async def jobs(server: tuple[MachineServer, str], clock: RunClock, place: FakePlace) -> Jobs:
    return Jobs(clock, place, {1: 20.0, 2: 40.0}, server[0].show)


@pytest.fixture
async def machine(server: tuple[MachineServer, str], jobs: Jobs) -> AsyncIterator[Machine]:
    """The machine behind a real connection."""
    await server[0].start(jobs)
    async with Client(server[1]) as client:
        namespaces = {uri: i for i, uri in enumerate(await client.get_namespace_array())}
        machines = await client.nodes.objects.get_child_from_string(
            f"{namespaces[MACHINERY]}:Machines"
        )
        [node] = await machines.get_children()
        yield Machine(client, node, namespaces)


def example(name: str, kind: str) -> Any:  # noqa: ANN401 - see TYPES
    text = (EXAMPLES / f"{name}.json").read_text(encoding="utf-8")
    return JsonDecoder(JsonContext()).decode_structure(getattr(TYPES, kind), json.loads(text))


def job_order(number: int = 7, part: str = "B1", program: int = 1) -> Any:  # noqa: ANN401 - see TYPES
    order = example("job-order", "ISA95JobOrderDataType")
    order.JobOrderID = str(number)
    order.MaterialRequirements[0].MaterialLotID = part
    order.JobOrderParameters[0].Value = ua.Variant(program, ua.VariantType.UInt32)
    return order


def state_of(response: Any) -> str:  # noqa: ANN401 - see TYPES
    text: str = response.JobState[0].StateText.Text
    return text


async def settle() -> None:
    """Let the work that waits for the clock continue."""
    for _ in range(50):
        await asyncio.sleep(0)


async def test_a_job_has_the_messages_of_the_examples(machine: Machine, clock: RunClock) -> None:
    changes = Changes()
    subscription = await machine.client.create_subscription(0, changes)
    await subscription.subscribe_data_change(await machine.responses(), queuesize=10)
    assert await changes.next() == []

    assert await machine.start(example("job-order", "ISA95JobOrderDataType")) == NO_ERROR

    assert await changes.next() == [example("accepted", "ISA95JobResponseDataType")]
    assert await changes.next() == [example("running", "ISA95JobResponseDataType")]
    clock.advance_to(24.9)
    await settle()
    assert changes.queue.empty()
    clock.advance_to(25.0)
    assert await changes.next() == [example("done", "ISA95JobResponseDataType")]


async def test_a_step_that_is_late_ends_after_its_extra_time(
    machine: Machine, clock: RunClock, place: FakePlace
) -> None:
    place.extra_seconds = 60.0
    await machine.start(job_order())
    await clock.wait_until_idle()

    clock.advance_to(84.0)
    await clock.wait_until_idle()
    assert state_of(await machine.last()) == "Running"
    clock.advance_to(85.0)
    await clock.wait_until_idle()
    assert state_of(await machine.last()) == "Ended"


async def test_a_problem_during_the_work_makes_the_job_longer(
    machine: Machine, clock: RunClock, place: FakePlace
) -> None:
    await machine.start(job_order())
    await clock.wait_until_idle()
    place.delays = [180.0, 5.0]

    clock.advance_to(25.0)
    await clock.wait_until_idle()
    clock.advance_to(205.0)
    await clock.wait_until_idle()
    clock.advance_to(209.0)
    await clock.wait_until_idle()
    assert state_of(await machine.last()) == "Running"
    clock.advance_to(210.0)
    await clock.wait_until_idle()

    assert state_of(await machine.last()) == "Ended"


async def test_a_job_fails_when_nobody_knows_if_it_can_end(
    machine: Machine, clock: RunClock, place: FakePlace
) -> None:
    await machine.start(job_order())
    await clock.wait_until_idle()
    place.delays = [Unavailable("The world is away.")]

    clock.advance_to(25.0)
    await clock.wait_until_idle()

    assert state_of(await machine.last()) == "Aborted"


async def test_a_job_holds_the_clock_only_while_it_has_work(
    machine: Machine, clock: RunClock
) -> None:
    await machine.start(job_order())
    await asyncio.wait_for(clock.wait_until_idle(), 5)
    assert clock.take_worked()

    clock.advance_to(25.0)
    await asyncio.wait_for(clock.wait_until_idle(), 5)
    assert state_of(await machine.last()) == "Ended"


async def test_the_machine_counts_the_states_of_its_last_job(
    machine: Machine, clock: RunClock, jobs: Jobs
) -> None:
    assert jobs.take_new_reports() is None
    await machine.start(job_order())
    await clock.wait_until_idle()
    clock.advance_to(25.0)
    await clock.wait_until_idle()

    assert jobs.take_new_reports() == OrderReports(7, 3)
    assert jobs.take_new_reports() is None


async def test_the_same_order_number_does_not_start_the_work_again(
    machine: Machine, clock: RunClock, place: FakePlace
) -> None:
    assert await machine.start(job_order()) == NO_ERROR
    assert await machine.start(job_order()) == NO_ERROR
    await clock.wait_until_idle()
    clock.advance_to(25.0)
    await clock.wait_until_idle()

    assert await machine.start(job_order()) == NO_ERROR

    assert state_of(await machine.last()) == "Ended"
    assert place.started == [7]


async def test_two_calls_with_the_same_number_at_the_same_time_start_one_job(
    machine: Machine, place: FakePlace
) -> None:
    async with Client(machine.client.server_url.geturl()) as second:
        other = Machine(second, second.get_node(machine.node.nodeid), machine.namespaces)
        both = asyncio.gather(machine.start(job_order()), other.start(job_order()))
        first, again = await both

    assert (first, again) == (NO_ERROR, NO_ERROR)
    assert place.started == [7]


async def test_the_machine_refuses_a_second_job_while_it_is_busy_and_takes_it_later(
    machine: Machine, clock: RunClock
) -> None:
    await machine.start(job_order(7))
    assert await machine.start(job_order(8)) == BUSY
    assert [entry.JobOrderID for entry in await (await machine.responses()).read_value()] == ["7"]
    await clock.wait_until_idle()
    clock.advance_to(25.0)
    await clock.wait_until_idle()

    assert await machine.start(job_order(8)) == NO_ERROR

    assert [entry.JobOrderID for entry in await (await machine.responses()).read_value()] == [
        "7",
        "8",
    ]


@pytest.mark.parametrize("part", ["", "B2"])
async def test_the_machine_refuses_a_start_when_the_part_is_not_in_it(
    machine: Machine, place: FakePlace, part: str
) -> None:
    place.part_name = part

    assert await machine.start(job_order()) == NO_PART

    assert place.started == []


async def test_the_machine_refuses_an_unknown_program(machine: Machine, place: FakePlace) -> None:
    assert await machine.start(job_order(program=9)) == UNKNOWN_PROGRAM
    assert place.looks == 0


async def test_the_machine_says_when_it_cannot_start_now(
    machine: Machine, place: FakePlace
) -> None:
    place.part_name = Unavailable("The world program did not answer.")
    assert await machine.start(job_order()) == UNAVAILABLE
    place.part_name = "B1"
    place.extra_seconds = Unavailable("The world program did not answer.")
    assert await machine.start(job_order()) == UNAVAILABLE

    place.extra_seconds = 0.0
    assert await machine.start(job_order()) == NO_ERROR


async def test_an_order_number_must_be_a_positive_32_bit_number(machine: Machine) -> None:
    arabic_seven = "\N{ARABIC-INDIC DIGIT SEVEN}"
    for number in ("", "0", "-3", "07", "seven", "2147483648", arabic_seven):
        order = replace(job_order(), JobOrderID=number)

        assert await machine.start(order) == INVALID, number


async def test_a_job_order_without_a_program_or_a_part_is_not_valid(machine: Machine) -> None:
    for name in ("JobOrderParameters", "MaterialRequirements"):
        nothing: tuple[object, ...] = (None, [])
        for value in nothing:
            order = replace(job_order(), **{name: value})

            assert await machine.start(order) == INVALID, name


async def test_the_type_of_the_program_number_must_be_correct(machine: Machine) -> None:
    order = job_order()
    order.JobOrderParameters[0].Value = ua.Variant("1", ua.VariantType.String)

    assert await machine.start(order) == INVALID


async def test_the_active_job_ends_before_the_program_stops(
    machine: Machine, clock: RunClock, jobs: Jobs
) -> None:
    await machine.start(job_order(7))
    stopping = asyncio.create_task(jobs.stop(5))
    await settle()
    assert await machine.start(job_order(8)) == UNAVAILABLE
    clock.advance_to(25.0)
    await stopping

    assert state_of(await machine.last()) == "Ended"
    assert await machine.start(job_order(8)) == UNAVAILABLE


async def test_a_job_that_does_not_end_is_aborted_when_the_program_stops(
    machine: Machine, clock: RunClock, jobs: Jobs
) -> None:
    await machine.start(job_order())
    await clock.wait_until_idle()
    clock.advance_to(9.0)

    await jobs.stop(0)

    assert await machine.last() == example("failed", "ISA95JobResponseDataType")


async def test_a_client_can_ask_for_the_response_of_a_job(
    machine: Machine, clock: RunClock
) -> None:
    await machine.start(job_order())
    await clock.wait_until_idle()
    clock.advance_to(25.0)
    await clock.wait_until_idle()
    results = await machine.management((JOBS, "JobOrderResults"))
    by_id = await machine.management(
        (JOBS, "JobOrderResults"), (JOB_CONTROL, "RequestJobResponseByJobOrderID")
    )
    by_state = await machine.management(
        (JOBS, "JobOrderResults"), (JOB_CONTROL, "RequestJobResponseByJobOrderState")
    )
    done = example("done", "ISA95JobResponseDataType")

    assert await results.call_method(by_id.nodeid, "7") == [done, NO_ERROR]
    _, unknown = await results.call_method(by_id.nodeid, "8")
    assert unknown == 1 << 1
    for state, found in ((done.JobState, [done]), ([TYPES.ISA95StateDataType()], [])):
        assert await results.call_method(by_state.nodeid, state) == [found, NO_ERROR]


async def test_a_client_can_call_the_methods_of_the_type(machine: Machine) -> None:
    """OPC 10000-4 permits this, and the generated clients of some libraries do it."""
    index = machine.namespaces[JOB_CONTROL]
    control = await machine.management((JOBS, "JobOrderControl"))
    results = await machine.management((JOBS, "JobOrderResults"))
    order = ua.Variant(job_order(), ua.VariantType.ExtensionObject)
    texts = ua.Variant.array(ua.VariantType.LocalizedText, [])

    [status] = await call_method_with_variants(control, ua.NodeId(7004, index), [order, texts])
    accepted, found = await results.call_method(ua.NodeId(7002, index), "7")

    assert status.Value == NO_ERROR
    assert (accepted.JobOrderID, found) == ("7", NO_ERROR)


async def test_the_machine_says_who_it_is(machine: Machine) -> None:
    async def text(name: str) -> object:
        return await (await machine.find((DEVICES, "Identification"), (DEVICES, name))).read_value()

    assert (await machine.node.read_browse_name()).Name == "cnc-1"
    assert await text("Manufacturer") == ua.LocalizedText("Frasmark")
    assert await text("Model") == ua.LocalizedText("M5")
    assert await text("SerialNumber") == "M5-cnc-1"
    assert await text("ProductInstanceUri") == "urn:estafet:M5-cnc-1"


async def test_the_machine_shows_its_active_program(machine: Machine, clock: RunClock) -> None:
    async def values() -> tuple[object, ...]:
        program = [(MACHINE_TOOL, "Production"), (MACHINE_TOOL, "ActiveProgram")]
        name = await machine.find(*program, (MACHINE_TOOL, "Name"))
        number = await machine.find(*program, (BASE, "NumberInList"))
        state = await machine.find(*program, (MACHINE_TOOL, "State"), (BASE, "CurrentState"))
        return (
            await name.read_value(),
            await number.read_value(),
            (await state.read_value()).Text,
        )

    mode = await machine.find(
        (MACHINE_TOOL, "Monitoring"), (MACHINE_TOOL, "MachineTool"), (MACHINE_TOOL, "OperationMode")
    )
    assert await mode.read_value() == 1
    await machine.start(job_order(program=2))
    await clock.wait_until_idle()
    assert await values() == ("Program 2", 2, "Running")
    clock.advance_to(45.0)
    await clock.wait_until_idle()
    assert await values() == ("Program 2", 2, "Ended")
