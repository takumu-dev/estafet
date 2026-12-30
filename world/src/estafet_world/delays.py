"""The problems that a person makes during a run: a machine is slow, or a vehicle stands still."""

from collections.abc import Callable, Mapping
from dataclasses import dataclass, replace
from enum import StrEnum
from threading import Lock

from estafet_common.run_file import RunFile

from estafet_world.refusals import UnknownName


class DelayState(StrEnum):
    """What happens with a delay at one time."""

    # The device did not come to the time when the delay starts.
    WAITING = "waiting"
    ACTIVE = "active"
    ENDED = "ended"


@dataclass(frozen=True, slots=True)
class DelayKind:
    """What goes wrong in a device, and how much longer its work then takes."""

    name: str
    seconds: float


# A machine needs more time for its process.
_SLOW = DelayKind("slow", 180.0)
# A vehicle stands still during its trip.
_STOPPED = DelayKind("stopped", 60.0)


def delay_kinds_of(run: RunFile) -> dict[str, DelayKind]:
    """Return what can go wrong in each machine and in each vehicle of a run."""
    return {machine.name: _SLOW for machine in run.machines} | {
        vehicle.name: _STOPPED for vehicle in run.vehicles
    }


@dataclass(frozen=True, slots=True)
class Delay:
    """One delay of a device. All times are in seconds on the clock of the run."""

    number: int
    device: str
    kind: DelayKind
    reported_at: float
    started_at: float | None = None

    def remaining_seconds_at(self, now: float) -> float:
        """Return how much longer the work of the device takes."""
        if self.started_at is None:
            return self.kind.seconds
        return max(0.0, self.started_at + self.kind.seconds - now)

    def state_at(self, now: float) -> DelayState:
        """Return what happens with the delay."""
        if self.started_at is None:
            return DelayState.WAITING
        return DelayState.ACTIVE if self.remaining_seconds_at(now) > 0 else DelayState.ENDED


@dataclass(frozen=True, slots=True)
class DeviceIsLate:
    """A device can have only one delay at a time."""

    device: str


class Delays:
    """All delays of a run. More than one thread can use them."""

    def __init__(self, kinds: Mapping[str, DelayKind], now: Callable[[], float]) -> None:
        """Take what can go wrong in each device, and the clock of the run."""
        self._kinds = kinds
        self._now = now
        self._delays: list[Delay] = []
        self._lock = Lock()

    @property
    def kinds(self) -> Mapping[str, DelayKind]:
        """What can go wrong in each device."""
        return self._kinds

    @property
    def now(self) -> float:
        """The time of the run."""
        return self._now()

    def add(self, device: str) -> Delay | UnknownName | DeviceIsLate:
        """Make the active work of a device longer, or its next work."""
        if device not in self._kinds:
            return UnknownName("device", device)
        with self._lock:
            now = self._now()
            last = self._last_of(device)
            if last is not None and self._delays[last].state_at(now) is not DelayState.ENDED:
                return DeviceIsLate(device)
            delay = Delay(len(self._delays) + 1, device, self._kinds[device], now)
            self._delays.append(delay)
            return delay

    def start_or_continue(self, device: str) -> float | UnknownName:
        """Return how much longer the work of a device takes. A delay that waits starts now."""
        if device not in self._kinds:
            return UnknownName("device", device)
        with self._lock:
            last = self._last_of(device)
            if last is None:
                return 0.0
            now = self._now()
            if self._delays[last].started_at is None:
                self._delays[last] = replace(self._delays[last], started_at=now)
            return self._delays[last].remaining_seconds_at(now)

    def all(self) -> tuple[Delay, ...]:
        """Return all delays, in the sequence in which they came."""
        with self._lock:
            return tuple(self._delays)

    def _last_of(self, device: str) -> int | None:
        """Return the position of the last delay of a device."""
        return next(
            (
                position
                for position in reversed(range(len(self._delays)))
                if self._delays[position].device == device
            ),
            None,
        )
