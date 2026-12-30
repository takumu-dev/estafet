"""Shows how fast the 3D world is."""

import asyncio
import logging
import time
from collections.abc import Callable

from estafet_common import RunClock

_LOG = logging.getLogger("world")
# The time between two reports of the speed, in seconds of real time.
_REPORT_INTERVAL = 30.0
# A world with less than this part of the necessary speed is slow. A small difference is normal.
_SUFFICIENT = 0.95


class SpeedReport:
    """Compares the clock of the 3D world with the clock of the computer.

    A speed of 1 is real time.
    """

    def __init__(
        self, clock: RunClock, setting: float, real_time: Callable[[], float] = time.monotonic
    ) -> None:
        """Start the measurement."""
        self._clock = clock
        self._setting = setting
        self._real_time = real_time
        self._start = self._last = (real_time(), clock.now)

    def show_last(self) -> None:
        """Show the speed since the last report."""
        now = (self._real_time(), self._clock.now)
        self._show("The speed of the 3D world is", self._last, now)
        self._last = now

    def show_average(self) -> None:
        """Show the speed since the start."""
        now = (self._real_time(), self._clock.now)
        self._show("The average speed of the 3D world was", self._start, now)

    async def repeat(self) -> None:
        """Show the speed again and again."""
        while True:
            await asyncio.sleep(_REPORT_INTERVAL)
            self.show_last()

    def _show(self, text: str, start: tuple[float, float], end: tuple[float, float]) -> None:
        real, simulated = end[0] - start[0], end[1] - start[1]
        if real <= 0:
            return
        speed = simulated / real
        # With two digits, a speed of 0.945 looks like 0.95, which is the limit of a release.
        _LOG.info("%s %.3f, and the setting is %g.", text, speed, self._setting)
        if speed < _SUFFICIENT * self._setting:
            _LOG.warning("The computer is too slow for this setting, so the run needs more time.")
