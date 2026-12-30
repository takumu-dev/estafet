"""Counts the messages between programs that do not answer each other.

The clock of the calculated world must not move while a message is on its way. The world gets the
number of messages from the sender, and gives it to the receiver.
"""

import asyncio
import logging
from collections import Counter
from collections.abc import Mapping

_LOG = logging.getLogger("mailbox")
# The longest time that a message needs, in seconds of real time. After it, the message is lost.
_LOST_SECONDS = 5.0


class Mailbox:
    """The number of messages to and from each other program."""

    def __init__(self, lost_seconds: float = _LOST_SECONDS) -> None:
        """Start without messages."""
        self._lost_seconds = lost_seconds
        self._sent = Counter[str]()
        self._received = Counter[str]()
        self._changed = asyncio.Event()

    @property
    def sent(self) -> Mapping[str, int]:
        """The number of messages to each program, from the start on."""
        return self._sent

    def count_sent(self, program: str) -> None:
        """Say that a message goes to a program now."""
        self._sent[program] += 1

    def count_received(self, program: str) -> None:
        """Say that a message came from a program. Its work must hold the clock before this."""
        self._received[program] += 1
        self._changed.set()

    async def wait_until_received(self, counts: Mapping[str, int]) -> None:
        """Wait until these numbers of messages came from the other programs."""
        try:
            async with asyncio.timeout(self._lost_seconds):
                while any(self._received[name] < count for name, count in counts.items()):
                    self._changed.clear()
                    await self._changed.wait()
        except TimeoutError:
            for name, count in counts.items():
                if (missing := count - self._received[name]) > 0:
                    _LOG.warning("%d messages of %s did not come.", missing, name)
                    self._received[name] = count
