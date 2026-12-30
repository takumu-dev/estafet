"""How the parts of each machine type move while the machine works.

The launcher makes a joint for each moving part, and the world program moves it. The movement only
shows what the machine does: it touches nothing, and it changes no time. Lengths are in metres and
angles in radians. 0 is the start position, where the arm has free space.
"""

import itertools
import math
from collections.abc import Iterator, Mapping
from dataclasses import dataclass
from types import MappingProxyType
from typing import Literal, Protocol

_FULL_TURN = 2 * math.pi
# A turning part gets its next target after so many turns. It does not stop between two targets.
_TURNS_FOR_EACH_TARGET = 100
# A position that is less than this after the end of a turn is still the end of the turn.
_ROUNDING = 1e-6

# x, y and z in the machine. The place for the part is at the origin, z points up, and the arm comes
# from the negative y.
type Direction = tuple[int, int, int]
type Joint = Literal["prismatic", "revolute"]


class MovingPart(Protocol):
    """A part of a machine on one joint."""

    @property
    def name(self) -> str:
        """The name of the part. No other part of the machine has it."""

    @property
    def joint(self) -> Joint:
        """The type of the joint: for a straight way, or for a turn."""

    @property
    def axis(self) -> Direction:
        """The direction of the way, or the line around which the part turns."""

    @property
    def speed(self) -> float:
        """How fast the part moves, in metres or radians per second."""

    def targets(self, position: float) -> Iterator[float]:
        """Return where the part goes while the machine works, one target after the other."""

    def rest(self, position: float) -> float:
        """Return where the part goes from a position when the machine does not work any more."""


@dataclass(frozen=True, slots=True)
class Slide:
    """A part that moves on a straight way, from one stop to the next one and then again."""

    name: str
    axis: Direction
    speed: float
    # The positions on the way. A part with only one stop stays there until the end of the work.
    stops: tuple[float, ...]

    @property
    def joint(self) -> Joint:
        """The part moves on a straight way."""
        return "prismatic"

    def targets(self, _position: float) -> Iterator[float]:
        """Return each stop, again and again."""
        return itertools.cycle(self.stops) if len(self.stops) > 1 else iter(self.stops)

    def rest(self, _position: float) -> float:
        """Return the start position."""
        return 0.0


@dataclass(frozen=True, slots=True)
class Turn:
    """A part that turns in one direction."""

    name: str
    axis: Direction
    speed: float

    @property
    def joint(self) -> Joint:
        """The part turns."""
        return "revolute"

    def targets(self, position: float) -> Iterator[float]:
        """Return positions that are far away, so that the part turns without a stop."""
        way = _TURNS_FOR_EACH_TARGET * _FULL_TURN
        return itertools.count(position + way, way)

    def rest(self, position: float) -> float:
        """Return the end of the turn. The part then looks the same as in its start position."""
        return math.ceil(position / _FULL_TURN - _ROUNDING) * _FULL_TURN


# The parts of each machine type, from the body of the machine to the tool. Each part carries the
# next one. machine_models.py in launcher/ has their shapes.
MACHINE_MOVEMENTS: Mapping[str, tuple[MovingPart, ...]] = MappingProxyType(
    {
        # The head goes down, and the tool turns and moves across above the part.
        "cnc": (
            Slide("head", (0, 0, 1), speed=0.9, stops=(-0.58,)),
            Slide("carriage", (0, 1, 0), speed=0.04, stops=(0.045, -0.045)),
            Turn("tool", (0, 0, 1), speed=1.5 * _FULL_TURN),
        ),
        # The measuring head goes down, and moves across above the part.
        "inspection": (
            Slide("carriage", (0, 1, 0), speed=0.04, stops=(0.05, -0.05)),
            Slide("probe", (0, 0, 1), speed=0.9, stops=(-0.55,)),
        ),
        # The head goes down, and the arm with the nozzles turns above the part.
        "wash": (
            Slide("lift", (0, 0, 1), speed=0.9, stops=(-0.55,)),
            Turn("spray_arm", (0, 0, 1), speed=_FULL_TURN),
        ),
    }
)
