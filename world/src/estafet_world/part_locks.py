"""Locks each part of the 3D world to the object that holds it.

The physics engine moves the robots, and it calculates the contacts of the parts with the fingers,
the fork and the surfaces. With friction alone, a part can slip. Thus a lock also keeps each part
where it is on its holder. A part never has more than one lock: the old one opens first, and the new
one closes when the part is in the correct position on the next holder.
"""

import logging
import math
from collections.abc import Iterable, Sequence
from dataclasses import dataclass, replace

from estafet_common.run_file import Part

from estafet_world.holders import Grip, Gripper, Holder, Offset, Stand, Try, nearest
from estafet_world.simulation import LockSimulation

_LOG = logging.getLogger("world")
# How often the program looks at the parts, in seconds. The fingers need more time to close.
_INTERVAL = 0.01
# A part that moves less than this between two reports of the positions stands still, in metres.
_STILL = 0.00002
# How long a lock can take to obey, in seconds. After this time, there is an error in the log.
_ANSWER_SECONDS = 1.0
# How long a gripper can need to take a part, in seconds. After this time, there is an error too.
_TAKE_SECONDS = 1.0


@dataclass(frozen=True, slots=True)
class _Free:
    """Nothing holds the part. It falls, or it is between two holders."""

    since: float
    # The gripper that has the part, and since when. The lock needs a position that is newer.
    gripper: Gripper | None = None
    gripper_since: float = 0.0
    is_reported: bool = False


@dataclass(frozen=True, slots=True)
class _Standing:
    """The part is locked to a stand."""

    stand: Stand
    # The gripper that tries to take the part, and is too far from its middle.
    missed_by: Gripper | None = None


@dataclass(frozen=True, slots=True)
class _Carried:
    """The part is locked to a gripper."""

    gripper: Gripper


@dataclass(frozen=True, slots=True)
class _Changing:
    """The lock got a command, and did not obey yet."""

    holder: Holder
    offset: Offset
    since: float
    # The state after a lock that closes. None is for a lock that opens.
    closed: _Standing | _Carried | None
    is_reported: bool = False


type _State = _Free | _Standing | _Carried | _Changing


class PartLocks:
    """Decides which object holds each part, and writes each change into the log."""

    def __init__(
        self,
        parts: Iterable[Part],
        grippers: Sequence[Gripper],
        stands: Sequence[Stand],
        simulation: LockSimulation,
    ) -> None:
        """Start without a lock."""
        self._parts = tuple(parts)
        self._grippers = grippers
        self._stands = stands
        self._simulation = simulation
        self._states: dict[str, _State] = {part.name: _Free(self._now) for part in self._parts}
        self._poses = self._earlier_poses = simulation.poses()
        # The last try of each gripper that has its result in the log.
        self._reported_tries: dict[str, Try] = {}

    def holder_of(self, part: str) -> str | None:
        """Return the name of the object that holds a part now."""
        match self._states[part]:
            case _Standing(stand=stand):
                return stand.name
            case _Carried(gripper):
                return gripper.name
            case _:
                return None

    async def lock_all(self, seconds: float) -> list[str]:
        """Lock each part where it stands. Return the parts without a lock after this time."""
        end = self._now + seconds
        while (free := self._parts_without_lock()) and self._now < end:
            await self._simulation.clock.sleep(_INTERVAL)
            self._look()
        return free

    async def repeat(self) -> None:
        """Hold the parts until somebody cancels this."""
        while True:
            await self._simulation.clock.sleep(_INTERVAL)
            self._look()

    @property
    def _now(self) -> float:
        return self._simulation.clock.now

    def _parts_without_lock(self) -> list[str]:
        return [name for name in self._states if self.holder_of(name) is None]

    def _look(self) -> None:
        poses = self._simulation.poses()
        if poses.time > self._poses.time:
            self._earlier_poses, self._poses = self._poses, poses
        for part in self._parts:
            self._states[part.name] = self._next(part, self._states[part.name])
        for gripper in self._grippers:
            self._report_empty(gripper)

    def _next(self, part: Part, state: _State) -> _State:
        match state:
            case _Free():
                return self._find_holder(part, state)
            case _Standing():
                return self._stand(part, state)
            case _Carried(gripper):
                return state if gripper.keeps() else self._open(part, gripper)
            case _Changing():
                return self._after_change(part, state)

    def _grips(self, part: Part) -> list[tuple[Gripper, Grip]]:
        return [(gripper, gripper.grip(part, self._poses)) for gripper in self._grippers]

    def _stand(self, part: Part, state: _Standing) -> _State:
        """Keep the part on its stand, until a gripper takes it."""
        grips = self._grips(part)
        if any(grip in (Grip.TAKES, Grip.HOLDS) for _, grip in grips):
            return self._open(part, state.stand)
        missed_by = next((gripper for gripper, grip in grips if grip is Grip.MISSES), None)
        if missed_by is not None and missed_by is not state.missed_by:
            distance = missed_by.offset(part, self._poses).aside
            self._log(logging.ERROR, part, "is too far from the middle", missed_by, distance)
        return replace(state, missed_by=missed_by)

    def _find_holder(self, part: Part, state: _Free) -> _State:
        grips = self._grips(part)
        for gripper, grip in grips:
            if grip is Grip.HOLDS:
                return self._take(part, state, gripper)
        state = replace(state, gripper=None)
        if any(grip is Grip.TAKES for _, grip in grips):
            return self._wait_for_gripper(part, state)
        return self._put(part, state)

    def _take(self, part: Part, state: _Free, gripper: Gripper) -> _State:
        """Lock the part to a gripper, when there is a newer position of the part."""
        if gripper is not state.gripper:
            return replace(state, gripper=gripper, gripper_since=self._now)
        if self._poses.time <= state.gripper_since:
            return state
        return self._close(part, _Carried(gripper), gripper)

    def _wait_for_gripper(self, part: Part, state: _Free) -> _State:
        """Write an error when a robot stopped before it had the part."""
        if state.is_reported or self._now - state.since < _TAKE_SECONDS:
            return state
        stand, offset = nearest(self._stands, part, self._poses)
        text = "has no lock, because a robot stopped below it or around it"
        self._log(logging.ERROR, part, text, stand, offset.distance)
        return replace(state, is_reported=True)

    def _put(self, part: Part, state: _Free) -> _State:
        """Lock the part to its stand, when it does not move any more."""
        stand, offset = nearest(self._stands, part, self._poses)
        if not self._stands_still(part, stand, state.since):
            return state
        if stand.carries(offset):
            return self._close(part, _Standing(stand), stand)
        if not state.is_reported:
            self._log(
                logging.ERROR, part, "stands still, but is in no place", stand, offset.distance
            )
        return replace(state, is_reported=True)

    def _stands_still(self, part: Part, stand: Stand, since: float) -> bool:
        """Tell if the part moved with the stand, in two reports after a time."""
        if self._earlier_poses.time <= since:
            return False
        now, before = (stand.offset(part, poses) for poses in (self._poses, self._earlier_poses))
        return math.dist((now.x, now.y, now.z), (before.x, before.y, before.z)) <= _STILL

    def _close(self, part: Part, closed: _Standing | _Carried, holder: Holder) -> _Changing:
        self._simulation.close_lock(holder.model, part.name)
        return _Changing(holder, holder.offset(part, self._poses), self._now, closed)

    def _open(self, part: Part, holder: Holder) -> _Changing:
        self._simulation.open_lock(holder.model, part.name)
        return _Changing(holder, holder.offset(part, self._poses), self._now, None)

    def _after_change(self, part: Part, state: _Changing) -> _State:
        closes = state.closed is not None
        if self._simulation.lock_is_closed(state.holder.model, part.name) is closes:
            text = "is locked" if closes else "is released"
            # The fork moves up and down at this time, and its height is a little newer than the
            # position of the part. Thus the distance is the one that people see from above.
            self._log(logging.INFO, part, text, state.holder, state.offset.aside)
            return state.closed or _Free(self._now)
        if state.is_reported or self._now - state.since < _ANSWER_SECONDS:
            return state
        text = "waits too long for its lock" if closes else "waits too long for its release"
        self._log(logging.ERROR, part, text, state.holder, state.offset.aside)
        return replace(state, is_reported=True)

    def _report_empty(self, gripper: Gripper) -> None:
        """Write an error when a gripper did not get a part."""
        last = gripper.last_try()
        if last is None or self._reported_tries.get(gripper.name) == last:
            return
        if any(self._has(gripper, state) for state in self._states.values()):
            return
        self._reported_tries[gripper.name] = last
        distances = {part: gripper.offset(part, self._poses).distance for part in self._parts}
        nearest_part = min(distances, key=distances.__getitem__)
        self._log(logging.ERROR, nearest_part, last.problem, gripper, distances[nearest_part])

    @staticmethod
    def _has(gripper: Gripper, state: _State) -> bool:
        match state:
            case _Free():
                return state.gripper is gripper
            case _Carried():
                return state.gripper is gripper
            case _Changing():
                return state.holder is gripper
            case _Standing():
                return False

    @staticmethod
    def _log(level: int, part: Part, text: str, holder: Holder, distance: float) -> None:
        _LOG.log(
            level,
            "The part %s %s: %s, %.1f mm from the correct position.",
            part.name,
            text,
            holder.name,
            distance * 1000,
            extra={"part": part.name},
        )
