"""The clock of the calculated world. It stands still until all programs did their work."""

import asyncio
import time
from collections.abc import Callable, Collection
from dataclasses import dataclass

# How far the clock moves in one step, in seconds.
STEP = 0.5
# The name of the only program that is not a device.
SCHEDULER = "scheduler"


@dataclass(frozen=True, slots=True)
class OrderReports:
    """How many reports a device sent for one order."""

    order: int
    count: int


@dataclass(frozen=True, slots=True)
class Question:
    """Ask a program to do all its work for this time."""

    time: float
    reports: tuple[OrderReports, ...] = ()


@dataclass(frozen=True, slots=True)
class Confirmation:
    """The program did all its work for the time."""

    worked: bool
    reports: OrderReports | None = None


class Follower:
    """One program of the run. It can disconnect and connect again."""

    def __init__(self) -> None:
        """Start without a question."""
        self._open: tuple[Question, asyncio.Future[Confirmation]] | None = None
        self._asked = asyncio.Event()

    async def ask(self, question: Question) -> Confirmation:
        """Wait until the program is connected and confirms the time."""
        answer: asyncio.Future[Confirmation] = asyncio.get_running_loop().create_future()
        self._open = question, answer
        self._asked.set()
        return await answer

    async def next_question(self) -> Question:
        """Return the question that has no answer, or wait for the next one."""
        while self._open is None:
            self._asked.clear()
            await self._asked.wait()
        return self._open[0]

    def confirm(self, confirmation: Confirmation) -> None:
        """Answer the open question."""
        if self._open is not None:
            _, answer = self._open
            self._open = None
            if not answer.done():
                answer.set_result(confirmation)


class SteppedClock:
    """Moves the time of the run when no program has more work for the present time."""

    def __init__(
        self, devices: Collection[str], real_time: Callable[[], float] = time.monotonic
    ) -> None:
        """Wait for the scheduler and for the devices with these names.

        `real_time` gives the seconds of the computer. It only measures the steps.
        """
        self._read_real_time = real_time
        self._devices = {name: Follower() for name in devices}
        self._scheduler = Follower()
        self._now = STEP
        self._steps = 0
        self._real_time = 0.0

    @property
    def now(self) -> float:
        """The time in seconds. The programs wait for a time that is more than 0."""
        return self._now

    @property
    def steps(self) -> int:
        """The number of times that all programs did all their work for."""
        return self._steps

    @property
    def average_step(self) -> float:
        """The average real time of one step, in seconds.

        The first step does not count, because it waits for the start of all programs.
        """
        return self._real_time / (self._steps - 1) if self._steps > 1 else 0.0

    def follower(self, program: str) -> Follower | None:
        """Return the program with this name, or None when it is not in the run."""
        return self._scheduler if program == SCHEDULER else self._devices.get(program)

    async def run(self) -> None:
        """Move the clock without an end."""
        while True:
            start = self._read_real_time()
            await self._settle()
            if self._steps:
                self._real_time += self._read_real_time() - start
            self._steps += 1
            self._now += STEP

    async def _settle(self) -> None:
        """Ask the programs until no program has more work for this time.

        The devices are first, because the work of the scheduler depends on them. A program gets new
        work only from a different one, so the time is complete when one side had no work.
        """
        devices = await self._ask_devices()
        while True:
            reports = tuple(answer.reports for answer in devices if answer.reports is not None)
            scheduler = await self._scheduler.ask(Question(self._now, reports))
            if not scheduler.worked:
                return
            devices = await self._ask_devices()
            if not any(answer.worked for answer in devices):
                return

    async def _ask_devices(self) -> list[Confirmation]:
        question = Question(self._now)
        return await asyncio.gather(*(device.ask(question) for device in self._devices.values()))
