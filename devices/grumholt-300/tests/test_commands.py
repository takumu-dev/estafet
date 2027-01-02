"""The arm obeys api/arm-text/README.md and the rules that are the same for all devices."""

import asyncio
import re
from collections.abc import AsyncIterator, Awaitable, Callable
from pathlib import Path

import pytest
from estafet_common.arm.orders import FailureKind, MoveFailure, MoveOrder, Orders, Progress
from estafet_common.arm.program import KnownNames
from estafet_common.arm.testing import PLACES, FakeHardware, make_clock, make_orders
from estafet_grumholt_300.commands import Commands, Problem
from estafet_grumholt_300.lines import serve_lines

DEFINITION = Path(__file__).parents[3] / "api/arm-text"
NAMES = KnownNames(PLACES, ["B1", "feet-1"])
MOVE_8 = "MOVE 8 B1 WAITING-1 MACHINE-1"

type Ask = Callable[[str], Awaitable[str]]


def _example(name: str) -> str:
    return (DEFINITION / f"examples/{name}.txt").read_text(encoding="ascii").removesuffix("\n")


MOVE, STATE = _example("move"), _example("state")


@pytest.fixture
def hardware() -> FakeHardware:
    return FakeHardware(make_clock())


@pytest.fixture
def orders(hardware: FakeHardware) -> Orders:
    return make_orders(hardware)


@pytest.fixture
async def port(orders: Orders) -> AsyncIterator[int]:
    """The API of the arm, on a real connection."""
    async with serve_lines(
        "127.0.0.1", 0, Commands(orders, NAMES).answer, close_seconds=0
    ) as server:
        yield server.sockets[0].getsockname()[1]


@pytest.fixture
async def ask(port: int) -> AsyncIterator[Ask]:
    reader, writer = await asyncio.open_connection("127.0.0.1", port)

    async def ask(command: str) -> str:
        writer.write(command.encode() + b"\r\n")
        async with asyncio.timeout(5):
            return (await reader.readuntil(b"\r\n")).decode("ascii").removesuffix("\r\n")

    yield ask
    writer.close()


async def _end(ask: Ask, question: str = STATE) -> str:
    """Return the state of an order at its end."""
    while (state := await ask(question)) == _example("running"):
        pass
    return state


async def test_an_order_is_accepted_and_runs_until_it_is_done(
    ask: Ask, hardware: FakeHardware
) -> None:
    hardware.free.clear()

    assert await ask(MOVE) == _example("accepted")
    assert await ask(STATE) == _example("running")
    hardware.free.set()

    assert await _end(ask) == _example("done")


async def test_the_same_order_number_does_not_do_the_work_again(
    ask: Ask, hardware: FakeHardware
) -> None:
    await ask(MOVE)
    await _end(ask)

    assert await ask(MOVE) == _example("accepted")

    assert await ask(STATE) == _example("done")
    assert hardware.closes == 1


async def test_an_order_continues_after_the_connection_stops(
    port: int, hardware: FakeHardware
) -> None:
    hardware.free.clear()
    reader, writer = await asyncio.open_connection("127.0.0.1", port)
    writer.write(MOVE.encode() + b"\r\n")
    assert await reader.readline() == b"OK\r\n"
    writer.close()
    hardware.free.set()

    reader, writer = await asyncio.open_connection("127.0.0.1", port)
    writer.write(MOVE.encode() + b"\r\n")
    assert await reader.readline() == b"OK\r\n"
    state = b"RUNNING\r\n"
    while state == b"RUNNING\r\n":
        writer.write(STATE.encode() + b"\r\n")
        state = await reader.readline()
    writer.close()

    assert state == b"DONE\r\n"
    assert hardware.closes == 1


async def test_the_arm_refuses_a_second_order_while_it_is_busy(
    ask: Ask, hardware: FakeHardware
) -> None:
    hardware.free.clear()
    await ask(MOVE)

    assert await ask(MOVE_8) == _example("refusal")

    hardware.free.set()
    await _end(ask)
    # The refused number is free, so the scheduler can use it later.
    assert await ask("STATE 8") == "ERROR 10 UNKNOWN ORDER"
    assert await ask("MOVE 8 B1 MACHINE-1 WAITING-2") == "OK"
    assert await _end(ask, "STATE 8") == "DONE"


async def test_a_part_that_is_not_there_is_a_failure(ask: Ask, hardware: FakeHardware) -> None:
    assert await ask(MOVE.replace("WAITING-1", "WAITING-2")) == "OK"

    assert await _end(ask) == _example("failed")
    assert hardware.closes == 0


async def test_a_part_that_the_run_does_not_have_is_a_failure(
    ask: Ask, hardware: FakeHardware
) -> None:
    assert await ask(MOVE.replace("B1", "B9")) == "OK"

    assert await _end(ask) == _example("failed")
    assert hardware.closes == 0


@pytest.mark.parametrize(
    ("kind", "answer"),
    [
        (FailureKind.NO_PART, "FAILED 3 NO PART"),
        (FailureKind.PICK_MISSED, "FAILED 4 PICK MISSED"),
        (FailureKind.PART_LOST, "FAILED 5 PART LOST"),
        (FailureKind.NOT_IN_PLACE, "FAILED 6 NOT IN PLACE"),
        (FailureKind.OUT_OF_REACH, "FAILED 7 OUT OF REACH"),
        (FailureKind.FAULT, "FAILED 8 ARM FAULT"),
        (FailureKind.STOPPED, "FAILED 9 STOPPING"),
    ],
)
async def test_each_failure_has_its_code(kind: FailureKind, answer: str) -> None:
    async def fail(_order: MoveOrder, _progress: Progress) -> MoveFailure:
        return MoveFailure(kind, "A test.")

    orders = Orders(make_clock(), fail)
    commands = Commands(orders, NAMES)
    assert commands.answer(MOVE) == "OK"
    await orders.stop(seconds=5)

    assert commands.answer(STATE) == answer


@pytest.mark.parametrize(
    ("command", "answer"),
    [
        ("MOVE 7 B1 MOON WAITING-1", "ERROR 2 UNKNOWN PLACE"),
        ("MOVE 7 B1 WAITING-1 MOON", "ERROR 2 UNKNOWN PLACE"),
        ("STATE 9", "ERROR 10 UNKNOWN ORDER"),
        ("", "ERROR 11 SYNTAX"),
        ("HELLO", "ERROR 11 SYNTAX"),
        ("STATE", "ERROR 11 SYNTAX"),
        ("STATE 7 8", "ERROR 11 SYNTAX"),
        ("STATE seven", "ERROR 11 SYNTAX"),
        ("MOVE 7 B1 WAITING-1", "ERROR 11 SYNTAX"),
        ("MOVE 7  WAITING-1 WAITING-2", "ERROR 11 SYNTAX"),
        ("MOVE 7 B1  WAITING-1 WAITING-2", "ERROR 11 SYNTAX"),
        ("MOVE 0 B1 WAITING-1 WAITING-2", "ERROR 11 SYNTAX"),
        ("MOVE -7 B1 WAITING-1 WAITING-2", "ERROR 11 SYNTAX"),
        ("MOVE 2147483648 B1 WAITING-1 WAITING-2", "ERROR 11 SYNTAX"),
        ("MOVE 7 Ä1 WAITING-1 WAITING-2", "ERROR 11 SYNTAX"),
    ],
)
async def test_the_arm_refuses_a_command_with_the_reason(
    ask: Ask, hardware: FakeHardware, command: str, answer: str
) -> None:
    assert await ask(command) == answer
    assert hardware.closes == 0


async def test_small_letters_have_the_same_meaning(ask: Ask) -> None:
    assert await ask(MOVE.lower()) == "OK"
    assert await _end(ask, STATE.lower()) == "DONE"


async def test_the_hardware_gets_the_names_of_the_run_file() -> None:
    moves = list[MoveOrder]()

    async def move(order: MoveOrder, _progress: Progress) -> None:
        moves.append(order)

    orders = Orders(make_clock(), move)
    commands = Commands(orders, NAMES)
    assert commands.answer("MOVE 7 FEET-1 WAITING-1 MACHINE-1") == "OK"
    await orders.stop(seconds=5)

    assert moves == [MoveOrder(7, "feet-1", "waiting-1", "machine-1")]


async def test_the_active_order_ends_before_the_program_stops(
    ask: Ask, hardware: FakeHardware, orders: Orders
) -> None:
    hardware.free.clear()
    await ask(MOVE)

    stopping = asyncio.create_task(orders.stop(seconds=5))
    await asyncio.sleep(0)
    refusal = await ask(MOVE_8)
    hardware.free.set()
    await stopping

    assert refusal == "ERROR 9 STOPPING"
    assert await ask(STATE) == "DONE"


async def test_an_order_that_does_not_end_is_failed_when_the_program_stops(
    ask: Ask, hardware: FakeHardware, orders: Orders
) -> None:
    hardware.free.clear()
    await ask(MOVE)

    await orders.stop(seconds=0.01)

    assert await ask(STATE) == "FAILED 9 STOPPING"


def test_the_definition_has_all_codes() -> None:
    text = (DEFINITION / "README.md").read_text(encoding="utf-8")

    rows = re.findall(r"^\| (\d+) +\| `([A-Z ]+)` ", text, re.MULTILINE)

    assert [f"{code} {name}" for code, name in rows] == [str(problem) for problem in Problem]
