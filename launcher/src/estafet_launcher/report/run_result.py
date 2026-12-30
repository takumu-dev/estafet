"""What a run did, and what its first plan and the simple rule expected."""

from dataclasses import dataclass


@dataclass(frozen=True, slots=True)
class Outcome:
    """The result of one way to do all parts of a run."""

    total_seconds: float
    late_processes: int
    rejected_parts: int


@dataclass(frozen=True, slots=True)
class RunResult:
    """A complete run in 3D."""

    scenario: str
    factory: str
    version: str
    first_plan: Outcome
    actual: Outcome
    simple_rule: Outcome
    world_speed: float
    """The average speed of the 3D world. A speed of 1 is real time."""
    planner_errors: tuple[str, ...]
    """What was wrong in the plans that the planner made and did not use."""
    is_search_complete: bool
    """The computer was fast enough for the full search of the first plan."""
