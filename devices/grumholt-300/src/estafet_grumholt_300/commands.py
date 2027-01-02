"""The commands of the arm. See api/arm-text/README.md."""

import re
from enum import Enum

from estafet_common.arm.orders import (
    Busy,
    FailureKind,
    MoveFailure,
    MoveOrder,
    Orders,
    State,
    Stopping,
)
from estafet_common.arm.program import KnownNames

_ORDER_NUMBER = re.compile(r"[1-9][0-9]{0,9}")
_MAX_ORDER_NUMBER = 2_147_483_647


class Problem(Enum):
    """The codes with their texts. The name of each one is its text."""

    BUSY = 1
    UNKNOWN_PLACE = 2
    NO_PART = 3
    PICK_MISSED = 4
    PART_LOST = 5
    NOT_IN_PLACE = 6
    OUT_OF_REACH = 7
    ARM_FAULT = 8
    STOPPING = 9
    UNKNOWN_ORDER = 10
    SYNTAX = 11

    def __str__(self) -> str:
        """Return the code and the text, for example "1 BUSY"."""
        return f"{self.value} {self.name.replace('_', ' ')}"


_FAILURES = {
    FailureKind.NO_PART: Problem.NO_PART,
    FailureKind.PICK_MISSED: Problem.PICK_MISSED,
    FailureKind.PART_LOST: Problem.PART_LOST,
    FailureKind.NOT_IN_PLACE: Problem.NOT_IN_PLACE,
    FailureKind.OUT_OF_REACH: Problem.OUT_OF_REACH,
    FailureKind.FAULT: Problem.ARM_FAULT,
    FailureKind.STOPPED: Problem.STOPPING,
}


class Commands:
    """Answers the commands of the scheduler."""

    def __init__(self, orders: Orders, names: KnownNames) -> None:
        """Accept orders with these names. A command has each name in capital letters."""
        self._orders = orders
        self._places = {place.upper(): place for place in names.places}
        self._parts = {part.upper(): part for part in names.parts}

    def answer(self, line: str) -> str:
        """Return the answer to one line. The two have no line end."""
        words = line.upper().split(" ") if line.isascii() else []
        match words:
            case ["MOVE", number, part, origin, target] if part:
                return self._move(number, part, origin, target)
            case ["STATE", number]:
                return self._state(number)
            case _:
                return _error(Problem.SYNTAX)

    def _move(self, number: str, part: str, origin: str, target: str) -> str:
        order = _read_order(number)
        if order is None:
            return _error(Problem.SYNTAX)
        if not {origin, target} <= self._places.keys():
            return _error(Problem.UNKNOWN_PLACE)
        # The run can have no such part. Then the arm does not find it in its place.
        name = self._parts.get(part, part)
        result = self._orders.submit(
            MoveOrder(order, name, self._places[origin], self._places[target])
        )
        match result:
            case Busy():
                return _error(Problem.BUSY)
            case Stopping():
                return _error(Problem.STOPPING)
            case _:
                return "OK"

    def _state(self, number: str) -> str:
        order = _read_order(number)
        if order is None:
            return _error(Problem.SYNTAX)
        report = self._orders.report(order)
        if report is None:
            return _error(Problem.UNKNOWN_ORDER)
        match report.failure:
            case MoveFailure(kind=kind):
                return f"FAILED {_FAILURES[kind]}"
            case None:
                return "DONE" if report.state is State.DONE else "RUNNING"


def _error(problem: Problem) -> str:
    return f"ERROR {problem}"


def _read_order(text: str) -> int | None:
    if _ORDER_NUMBER.fullmatch(text) is None or int(text) > _MAX_ORDER_NUMBER:
        return None
    return int(text)
