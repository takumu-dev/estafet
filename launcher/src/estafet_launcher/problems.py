"""What is wrong in a factory."""

from dataclasses import dataclass


@dataclass(frozen=True, slots=True)
class FactoryProblem:
    """Why no run is possible in a factory, in one sentence."""

    text: str
    objects: tuple[str, ...] = ()
    """The names of the objects that have the problem, as in the run file."""
    area: str | None = None
    """The area that has the problem, when it is not one of its objects."""
