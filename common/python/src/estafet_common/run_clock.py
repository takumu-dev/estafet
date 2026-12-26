"""The clock of the run. All programs wait on this clock, and not on the clock of the computer."""

import asyncio
import heapq
import itertools


class RunClock:
    """The time of the run in seconds. Somebody else moves the clock with `advance_to`."""

    def __init__(self) -> None:
        """Start at 0."""
        self._now = 0.0
        self._numbers = itertools.count()
        self._waiting: list[tuple[float, int, asyncio.Future[None]]] = []

    @property
    def now(self) -> float:
        """The time in seconds."""
        return self._now

    def advance_to(self, time: float) -> None:
        """Move the clock, and wake everybody who waits for this time. It never goes back."""
        self._now = max(self._now, time)
        while self._waiting and self._waiting[0][0] <= self._now:
            _, _, waiter = heapq.heappop(self._waiting)
            if not waiter.done():
                waiter.set_result(None)

    async def wait_until(self, time: float) -> None:
        """Wait until the clock shows this time or a later one."""
        if time <= self._now:
            return
        waiter: asyncio.Future[None] = asyncio.get_running_loop().create_future()
        heapq.heappush(self._waiting, (time, next(self._numbers), waiter))
        await waiter

    async def sleep(self, seconds: float) -> None:
        """Wait for a time from now."""
        await self.wait_until(self._now + seconds)
