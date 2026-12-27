"""The smooth movements of the robots in the 3D world."""

from collections.abc import Callable

from estafet_common import RunClock

# How often a moving robot gets a new target, in seconds.
_COMMAND_INTERVAL = 0.01


def _smooth(progress: float) -> float:
    """Return a part of the way that starts and ends with no speed and no acceleration."""
    return progress**3 * (10 - 15 * progress + 6 * progress**2)


async def move_smoothly(
    clock: RunClock,
    origin: tuple[float, ...],
    target: tuple[float, ...],
    duration: float,
    command: Callable[[tuple[float, ...]], None],
) -> None:
    """Give a robot one position after the other, until it has its target.

    The caller starts at the last target and not at the real position, so that the command has no
    jump.
    """
    start = clock.now
    progress = 0.0
    while progress < 1.0:
        await clock.sleep(_COMMAND_INTERVAL)
        progress = min(1.0, (clock.now - start) / duration)
        share = _smooth(progress)
        command(tuple(a + (b - a) * share for a, b in zip(origin, target, strict=True)))
