"""Lines of text over TCP. This module knows the connection, and no commands."""

import asyncio
from collections.abc import AsyncIterator, Callable
from contextlib import asynccontextmanager, suppress

_LINE_END = b"\r\n"
# The longest line, without its end.
MAX_LENGTH = 200


@asynccontextmanager
async def serve_lines(
    host: str, port: int, answer: Callable[[str], str], close_seconds: float
) -> AsyncIterator[asyncio.Server]:
    """Answer each line with one line. There is one connection at a time, and the last one wins.

    A character that is not ASCII becomes the replacement character of Unicode. At the end, an open
    connection stays for this real time, so that the client can ask for the last state.
    """
    active: asyncio.StreamWriter | None = None

    async def talk(reader: asyncio.StreamReader, writer: asyncio.StreamWriter) -> None:
        nonlocal active
        # The client can be away without a message to this program, and then it connects again.
        if active is not None:
            active.close()
        active = writer
        try:
            while True:
                line = (await reader.readuntil(_LINE_END)).removesuffix(_LINE_END)
                writer.write(answer(line.decode("ascii", "replace")).encode("ascii") + _LINE_END)
                await writer.drain()
        except asyncio.IncompleteReadError, asyncio.LimitOverrunError, ConnectionError:
            # The client closed the connection, it is broken, or a line is too long.
            pass
        finally:
            writer.close()
            if active is writer:
                active = None

    async with await asyncio.start_server(talk, host, port, limit=MAX_LENGTH) as server:
        try:
            yield server
            server.close()
            with suppress(TimeoutError):
                async with asyncio.timeout(close_seconds):
                    await server.wait_closed()
        finally:
            server.close_clients()
