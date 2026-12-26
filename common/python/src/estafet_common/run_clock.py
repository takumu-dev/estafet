"""The clock of the run. All programs wait on this clock, and not on the clock of the computer."""

import asyncio
import heapq
import itertools
from collections.abc import Callable
from typing import Self


class RunClock:
    """The time of the run in seconds. Somebody else moves the clock with `advance_to`."""

    def __init__(self) -> None:
        """Start at 0."""
        self._now = 0.0
        self._numbers = itertools.count()
        self._waiting: list[tuple[float, int, asyncio.Future[None], Callable[[], None]]] = []
        self._holds = 0
        self._worked = False
        self._idle = asyncio.Event()
        self._idle.set()

    @property
    def now(self) -> float:
        """The time in seconds."""
        return self._now

    def advance_to(self, time: float) -> None:
        """Move the clock, and wake everybody who waits for this time. It never goes back."""
        self._now = max(self._now, time)
        while self._waiting and self._waiting[0][0] <= self._now:
            _, _, waiter, on_wake = heapq.heappop(self._waiting)
            if not waiter.done():
                on_wake()
                waiter.set_result(None)

    async def wait_until(self, time: float) -> None:
        """Wait until the clock shows this time or a later one."""
        if time > self._now:
            await self._wait(time, on_wake=lambda: None)

    async def sleep(self, seconds: float) -> None:
        """Wait for a time from now."""
        await self.wait_until(self._now + seconds)

    def hold(self) -> ClockHold:
        """Say that there is work which must end before the clock moves again.

        Only a clock that waits for its programs obeys this. The clock of the 3D world goes on.
        """
        return ClockHold(self)

    async def wait_until_idle(self) -> None:
        """Wait until no work holds the clock."""
        await self._idle.wait()

    def take_worked(self) -> bool:
        """Tell if there was work since the last call of this function."""
        worked, self._worked = self._worked, False
        return worked

    async def _wait(self, time: float, on_wake: Callable[[], None]) -> None:
        waiter: asyncio.Future[None] = asyncio.get_running_loop().create_future()
        heapq.heappush(self._waiting, (time, next(self._numbers), waiter, on_wake))
        await waiter

    def _start_work(self) -> None:
        self._holds += 1
        self._worked = True
        self._idle.clear()

    def _end_work(self) -> None:
        self._holds -= 1
        if self._holds == 0:
            self._idle.set()


class ClockHold:
    """Work that holds the clock, except while it waits for a later time."""

    def __init__(self, clock: RunClock) -> None:
        """Hold the clock from now on."""
        self._clock = clock
        self._holds = False
        self._take()

    def __enter__(self) -> Self:
        """Release the clock at the end of the block."""
        return self

    def __exit__(self, *_: object) -> None:
        """Release the clock."""
        self.release()

    def release(self) -> None:
        """Say that the work ended. A second call changes nothing."""
        if self._holds:
            self._holds = False
            self._clock._end_work()  # noqa: SLF001 - the two classes are one module

    async def sleep(self, seconds: float) -> None:
        """Wait for a time from now. The clock can move during this time."""
        time = self._clock.now + seconds
        if time > self._clock.now:
            self.release()
            # The clock takes the hold again before anybody can see that it is idle.
            await self._clock._wait(time, on_wake=self._take)  # noqa: SLF001 - see above

    def _take(self) -> None:
        self._holds = True
        self._clock._start_work()  # noqa: SLF001 - see above
