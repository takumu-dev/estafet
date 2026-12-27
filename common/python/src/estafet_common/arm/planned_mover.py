"""The movements of an arm in the calculated world, which has no joints and no fingers."""

from typing import Protocol

from estafet_common import RunClock
from estafet_common.arm.orders import FailureKind, MoveFailure, MoveOrder, Phase, Progress


class PlacesLink(Protocol):
    """The places in the reach of the arm."""

    async def part_in(self, place: str) -> str | MoveFailure:
        """Return the name of the part in a place. It is empty when there is no part."""

    async def put_part(self, part: str, place: str) -> MoveFailure | None:
        """Put a part into a place immediately."""


class PlannedMover:
    """Moves each part in exactly the planned time of the factory file."""

    def __init__(self, link: PlacesLink, clock: RunClock, seconds: float) -> None:
        """Take the planned time of one move."""
        self._link = link
        self._clock = clock
        self._seconds = seconds

    async def move(self, order: MoveOrder, progress: Progress) -> MoveFailure | None:
        """Do one order. The places in the order must exist."""
        with self._clock.hold() as hold:
            progress(Phase.PICK, 1)
            part = await self._link.part_in(order.origin)
            if isinstance(part, MoveFailure):
                return part
            if part != order.part:
                return MoveFailure(
                    FailureKind.NO_PART,
                    f"The part {order.part} is not in the place {order.origin}.",
                )
            await hold.sleep(self._seconds)
            return await self._link.put_part(order.part, order.target)
