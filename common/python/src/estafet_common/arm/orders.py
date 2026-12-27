"""The orders of an arm. They obey the rules that are the same for all devices."""

import asyncio
import logging
from collections.abc import AsyncIterator, Awaitable, Callable
from dataclasses import dataclass, replace
from enum import Enum, auto

from estafet_common import RunClock
from estafet_common.clock_link import OrderReports

_LOG = logging.getLogger("arm")


class State(Enum):
    """The state of an order."""

    ACCEPTED = auto()
    RUNNING = auto()
    DONE = auto()
    FAILED = auto()


# Each state, and the states that can come after it. A new phase or pick is also a new report, so an
# order can go from RUNNING to RUNNING.
_NEXT_STATES = {
    State.ACCEPTED: {State.RUNNING, State.DONE, State.FAILED},
    State.RUNNING: {State.RUNNING, State.DONE, State.FAILED},
    State.DONE: set[State](),
    State.FAILED: set[State](),
}


class Phase(Enum):
    """What the arm does."""

    NONE = auto()
    PICK = auto()
    CARRY = auto()
    PLACE = auto()
    RETURN = auto()


@dataclass(frozen=True, slots=True)
class MoveOrder:
    """Move a part from one place to another."""

    number: int
    part: str
    origin: str
    target: str


class FailureKind(Enum):
    """The groups of reasons why an order can fail."""

    # The part is not in the place where the move starts.
    NO_PART = auto()
    # The arm did not get the part.
    PICK_MISSED = auto()
    # The part fell out of the hand.
    PART_LOST = auto()
    # After the move, the part is not in the place where it must be.
    NOT_IN_PLACE = auto()
    OUT_OF_REACH = auto()
    # The hardware or the program has an error.
    FAULT = auto()
    # The program stopped before the move ended.
    STOPPED = auto()


@dataclass(frozen=True, slots=True)
class MoveFailure:
    """Why the arm could not do the order. The reason is a sentence for people."""

    kind: FailureKind
    reason: str


@dataclass(frozen=True, slots=True)
class MoveReport:
    """The state of an order at one time."""

    number: int
    state: State
    accepted_at: float
    phase: Phase = Phase.NONE
    picks: int = 0
    failure: MoveFailure | None = None
    ended_at: float | None = None

    @property
    def is_final(self) -> bool:
        """The order cannot change again."""
        return not _NEXT_STATES[self.state]


@dataclass(frozen=True, slots=True)
class Busy:
    """The arm refuses the order, because it does a different one."""

    active_number: int


@dataclass(frozen=True, slots=True)
class Stopping:
    """The arm refuses the order, because its program stops."""


class _Record:
    """All reports of one order."""

    def __init__(self, first: MoveReport) -> None:
        self.reports = [first]
        self._changed = asyncio.Event()

    @property
    def last(self) -> MoveReport:
        return self.reports[-1]

    def add(self, report: MoveReport) -> None:
        if report.state not in _NEXT_STATES[self.last.state]:
            message = f"An order cannot go from {self.last.state} to {report.state}."
            raise ValueError(message)
        self.reports.append(report)
        self._changed.set()
        self._changed = asyncio.Event()

    async def follow(self, index: int) -> AsyncIterator[MoveReport]:
        """Give each report from an index on, until the order ends."""
        while True:
            while index < len(self.reports):
                report = self.reports[index]
                index += 1
                yield report
                if report.is_final:
                    return
            await self._changed.wait()


type Progress = Callable[[Phase, int], None]
type Work = Callable[[MoveOrder, Progress], Awaitable[MoveFailure | None]]


class Orders:
    """Accepts one order at a time, and remembers all orders of the run."""

    def __init__(self, clock: RunClock, work: Work) -> None:
        """Do each accepted order with the function `work`."""
        self._clock = clock
        self._work = work
        self._records: dict[int, _Record] = {}
        self._known_reports: OrderReports | None = None
        self._active: MoveOrder | None = None
        self._task: asyncio.Task[None] | None = None
        self._stops = False

    def submit(self, order: MoveOrder) -> AsyncIterator[MoveReport] | Busy | Stopping:
        """Start an order, and give its reports. A known number does not start the work again."""
        known = self._records.get(order.number)
        if known is not None:
            return known.follow(len(known.reports) - 1)
        if self._stops:
            return Stopping()
        if self._active is not None:
            return Busy(self._active.number)
        record = _Record(MoveReport(order.number, State.ACCEPTED, self._clock.now))
        self._records[order.number] = record
        self._active = order
        # The order continues also when nobody reads the reports.
        self._task = asyncio.create_task(self._run(order, record))
        return record.follow(0)

    def report(self, number: int) -> MoveReport | None:
        """Return the last report of an order, or None for an unknown number."""
        record = self._records.get(number)
        return None if record is None else record.last

    def take_new_reports(self) -> OrderReports | None:
        """Return the number of reports of the last order, or None without a change.

        The arm does one order at a time, so an earlier order has no new reports.
        """
        if not self._records:
            return None
        number, record = next(reversed(self._records.items()))
        reports = OrderReports(number, len(record.reports))
        if reports == self._known_reports:
            return None
        self._known_reports = reports
        return reports

    async def stop(self, seconds: float) -> None:
        """Accept no more orders, and wait for the active one, so that no order stays open.

        After this real time, the active order is failed.
        """
        self._stops = True
        if self._task is not None:
            await asyncio.wait([self._task], timeout=seconds)
            self._task.cancel()
            await asyncio.wait([self._task])

    async def _run(self, order: MoveOrder, record: _Record) -> None:
        def progress(phase: Phase, picks: int) -> None:
            record.add(replace(record.last, state=State.RUNNING, phase=phase, picks=picks))

        fields = {"part": order.part, "order": order.number}
        _LOG.info("Moves the part from %s to %s.", order.origin, order.target, extra=fields)
        failure: MoveFailure | None = MoveFailure(
            FailureKind.FAULT, "The arm program has an error."
        )
        try:
            failure = await self._work(order, progress)
        except asyncio.CancelledError:
            failure = MoveFailure(FailureKind.STOPPED, "The arm program stopped.")
        finally:
            self._active = None
            record.add(
                replace(
                    record.last,
                    state=State.DONE if failure is None else State.FAILED,
                    failure=failure,
                    ended_at=self._clock.now,
                )
            )
            _LOG.info("The order is %s.", record.last.state.name.lower(), extra=fields)
