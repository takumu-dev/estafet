"""The jobs of the CNC. They obey the rules that are the same for all devices."""

import asyncio
import logging
from collections.abc import Awaitable, Callable, Mapping
from dataclasses import dataclass, replace
from enum import Enum, auto
from typing import Protocol

from estafet_common import RunClock
from estafet_common.clock_link import OrderReports
from estafet_common.run_clock import ClockHold

_LOG = logging.getLogger("cnc")


class State(Enum):
    """The state of a job."""

    ACCEPTED = auto()
    RUNNING = auto()
    DONE = auto()
    FAILED = auto()


# Each state, and the states that can come after it.
_NEXT_STATES = {
    State.ACCEPTED: {State.RUNNING, State.FAILED},
    State.RUNNING: {State.DONE, State.FAILED},
    State.DONE: set[State](),
    State.FAILED: set[State](),
}


@dataclass(frozen=True, slots=True)
class JobOrder:
    """Work on a part with a program."""

    number: int
    part: str
    program: int


@dataclass(frozen=True, slots=True)
class Job:
    """The state of a job order at one time."""

    order: JobOrder
    state: State
    accepted_at: float
    ended_at: float | None = None
    failure: str = ""


class Reason(Enum):
    """Why the machine refuses a job order."""

    BUSY = auto()
    NO_PART = auto()
    UNKNOWN_PROGRAM = auto()
    UNAVAILABLE = auto()


@dataclass(frozen=True, slots=True)
class Refusal:
    """The machine does not take the job order. Its number stays free."""

    reason: Reason
    message: str


@dataclass(frozen=True, slots=True)
class Unavailable:
    """Nobody can look into the machine now."""

    message: str


class PartPlace(Protocol):
    """The place for a part in the machine."""

    async def part(self) -> str | Unavailable:
        """Return the name of the part in the machine. It is empty when there is no part."""

    async def start_step(self, order: int) -> float | Unavailable:
        """Say that the machine starts to work on its part.

        Return how much longer than its program the work takes, in seconds. The same order again
        gets the same answer.
        """

    async def delay_seconds(self) -> float | Unavailable:
        """Return how many seconds longer the work takes now. It is 0 when the work can end."""


class Jobs:
    """Does one job at a time, and remembers all jobs of the run."""

    def __init__(
        self,
        clock: RunClock,
        place: PartPlace,
        durations: Mapping[int, float],
        on_change: Callable[[Job], Awaitable[None]],
    ) -> None:
        """Take the seconds of each program, and what must know each new state of a job."""
        self._clock = clock
        self._place = place
        self._durations = durations
        self._on_change = on_change
        self._jobs: dict[int, Job] = {}
        self._active: int | None = None
        self._task: asyncio.Task[None] | None = None
        self._stops = False
        # The machine looks at one request at a time.
        self._starting = asyncio.Lock()
        self._reports = OrderReports(0, 0)
        self._known_reports = self._reports

    async def start(self, order: JobOrder) -> Job | Refusal:
        """Start a job. A known number does not start the work again."""
        async with self._starting:
            known = self._jobs.get(order.number)
            if known is not None:
                return known
            seconds = await self._prepare(order)
            if isinstance(seconds, Refusal):
                return seconds
            # The clock stands still until the machine works and everybody knows it.
            hold = self._clock.hold()
            job = Job(order, State.ACCEPTED, self._clock.now)
            self._active = order.number
            self._reports = OrderReports(order.number, 0)
            await self._change(job)
            self._task = asyncio.create_task(self._work(job, seconds, hold))
            return job

    def all(self) -> tuple[Job, ...]:
        """Return all jobs of the run."""
        return tuple(self._jobs.values())

    def take_new_reports(self) -> OrderReports | None:
        """Return how many states the last job had until now, or None without a change.

        The machine does one job at a time, so an earlier job has no new states.
        """
        if self._reports == self._known_reports:
            return None
        self._known_reports = self._reports
        return self._reports

    async def stop(self, seconds: float) -> None:
        """Accept no more jobs, and wait for the active one, so that no job stays open.

        After this real time, the active job is failed.
        """
        self._stops = True
        async with self._starting:
            task = self._task
        if task is not None:
            await asyncio.wait([task], timeout=seconds)
            task.cancel()
            await asyncio.wait([task])

    async def _prepare(self, order: JobOrder) -> float | Refusal:
        """Check if the machine can do the job. Return how long the job takes, in seconds."""
        seconds = self._seconds_of_program(order)
        if isinstance(seconds, Refusal):
            return seconds
        part = await self._place.part()
        if isinstance(part, Unavailable):
            return Refusal(Reason.UNAVAILABLE, part.message)
        if part != order.part:
            return Refusal(Reason.NO_PART, f"The part {order.part} is not in the machine.")
        extra_seconds = await self._place.start_step(order.number)
        if isinstance(extra_seconds, Unavailable):
            return Refusal(Reason.UNAVAILABLE, extra_seconds.message)
        # The program can stop while the machine looks for the part.
        seconds = self._seconds_of_program(order)
        return seconds if isinstance(seconds, Refusal) else seconds + extra_seconds

    def _seconds_of_program(self, order: JobOrder) -> float | Refusal:
        seconds = self._durations.get(order.program)
        if seconds is None:
            return Refusal(Reason.UNKNOWN_PROGRAM, f"The program {order.program} is unknown.")
        if self._stops:
            return Refusal(Reason.UNAVAILABLE, "The CNC program stops.")
        if self._active is not None:
            return Refusal(Reason.BUSY, f"The machine is busy with the order {self._active}.")
        return seconds

    async def _work(self, job: Job, seconds: float, hold: ClockHold) -> None:
        fields = {"part": job.order.part, "order": job.order.number}
        _LOG.info("The program %d starts.", job.order.program, extra=fields)
        with hold:
            end = replace(job, state=State.DONE)
            try:
                await self._change(replace(job, state=State.RUNNING))
                await hold.sleep(job.accepted_at + seconds - self._clock.now)
                problem = await self._wait_for_delays(hold)
                if problem is not None:
                    end = replace(job, state=State.FAILED, failure=problem.message)
            except asyncio.CancelledError:
                end = replace(job, state=State.FAILED, failure="The CNC program stopped.")
            self._active = None
            await self._change(replace(end, ended_at=self._clock.now))
        _LOG.info("The job is %s.", end.state.name.lower(), extra=fields)

    async def _wait_for_delays(self, hold: ClockHold) -> Unavailable | None:
        """Wait until nothing makes the work longer."""
        while (seconds := await self._place.delay_seconds()) != 0:
            if isinstance(seconds, Unavailable):
                return seconds
            await hold.sleep(seconds)
        return None

    async def _change(self, job: Job) -> None:
        number = job.order.number
        last = self._jobs.get(number)
        if last is not None and job.state not in _NEXT_STATES[last.state]:
            message = f"A job cannot go from {last.state} to {job.state}."
            raise ValueError(message)
        self._jobs[number] = job
        self._reports = OrderReports(number, self._reports.count + 1)
        await self._on_change(job)
