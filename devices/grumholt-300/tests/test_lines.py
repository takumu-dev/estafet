"""The connection of the arm, without its commands."""

import asyncio
from collections.abc import AsyncIterator

import pytest
from estafet_grumholt_300.lines import MAX_LENGTH, serve_lines

type Connection = tuple[asyncio.StreamReader, asyncio.StreamWriter]


def _answer(line: str) -> str:
    return f"<{line!a}>"


@pytest.fixture
async def port() -> AsyncIterator[int]:
    async with serve_lines("127.0.0.1", 0, _answer, close_seconds=0) as server:
        yield server.sockets[0].getsockname()[1]


async def _send(connection: Connection, data: bytes) -> None:
    _, writer = connection
    writer.write(data)
    await writer.drain()


async def _read(connection: Connection) -> bytes:
    """Return the next line, or nothing when the arm closed the connection."""
    async with asyncio.timeout(5):
        try:
            return await connection[0].readline()
        except ConnectionError:
            return b""


async def _close(connection: Connection) -> None:
    connection[1].close()


async def test_each_line_gets_one_answer(port: int) -> None:
    client = await asyncio.open_connection("127.0.0.1", port)

    await _send(client, b"FIRST\r\nSECOND\r\n")

    assert await _read(client) == b"<'FIRST'>\r\n"
    assert await _read(client) == b"<'SECOND'>\r\n"
    await _close(client)


async def test_a_line_ends_with_two_characters(port: int) -> None:
    client = await asyncio.open_connection("127.0.0.1", port)

    await _send(client, b"FIRST\nSECOND\r")
    await _send(client, b"\r\n")

    assert await _read(client) == b"<'FIRST\\nSECOND\\r'>\r\n"
    await _close(client)


async def test_a_character_that_is_not_ascii_is_replaced(port: int) -> None:
    client = await asyncio.open_connection("127.0.0.1", port)

    await _send(client, b"\xc4\r\n")

    assert await _read(client) == b"<'\\ufffd'>\r\n"
    await _close(client)


async def test_a_new_connection_closes_the_earlier_one(port: int) -> None:
    first = await asyncio.open_connection("127.0.0.1", port)
    await _send(first, b"FIRST\r\n")
    await _read(first)

    second = await asyncio.open_connection("127.0.0.1", port)
    await _send(second, b"SECOND\r\n")

    assert await _read(second) == b"<'SECOND'>\r\n"
    assert await _read(first) == b""
    await _send(second, b"THIRD\r\n")
    assert await _read(second) == b"<'THIRD'>\r\n"
    await _close(first)
    await _close(second)


async def test_a_client_can_connect_again(port: int) -> None:
    for _ in range(3):
        client = await asyncio.open_connection("127.0.0.1", port)
        await _send(client, b"HELLO\r\n")
        assert await _read(client) == b"<'HELLO'>\r\n"
        await _close(client)


async def test_a_line_that_is_too_long_closes_the_connection(port: int) -> None:
    client = await asyncio.open_connection("127.0.0.1", port)
    longest = b"A" * MAX_LENGTH

    await _send(client, longest + b"\r\n")
    assert await _read(client) == b"<'" + longest + b"'>\r\n"
    await _send(client, longest + b"A\r\n")
    assert await _read(client) == b""
    await _close(client)


async def test_a_client_can_ask_for_the_last_state_before_the_connection_closes() -> None:
    async def serve() -> None:
        async with serve_lines("127.0.0.1", 0, _answer, close_seconds=5) as server:
            port.set_result(server.sockets[0].getsockname()[1])
            await stop.wait()

    port, stop = asyncio.Future[int](), asyncio.Event()
    # The group ends when the program does not wait longer than the client needs.
    async with asyncio.timeout(4), asyncio.TaskGroup() as tasks:
        tasks.create_task(serve())
        client = await asyncio.open_connection("127.0.0.1", await port)
        await _send(client, b"FIRST\r\n")
        await _read(client)

        stop.set()
        await asyncio.sleep(0)
        await _send(client, b"LAST\r\n")

        assert await _read(client) == b"<'LAST'>\r\n"
        await _close(client)


async def test_a_client_that_stays_does_not_stop_the_end_of_the_program() -> None:
    async with serve_lines("127.0.0.1", 0, _answer, close_seconds=0.01) as server:
        client = await asyncio.open_connection("127.0.0.1", server.sockets[0].getsockname()[1])
        await _send(client, b"FIRST\r\n")
        await _read(client)

    assert await _read(client) == b""
    await _close(client)
