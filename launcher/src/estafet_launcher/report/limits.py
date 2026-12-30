"""The limits of a run in 3D before a release."""

from collections.abc import Iterator

from estafet_launcher.report.run_result import RunResult

_LARGEST_EXTRA_TIME = 0.10
# The clock of the 3D world does not wait for the programs. A slower world hides that they are late.
_SMALLEST_WORLD_SPEED = 0.95


def missed_limits(run: RunResult) -> Iterator[str]:
    """Return one sentence for each limit that the run did not keep."""
    extra_time = run.actual.total_seconds / run.first_plan.total_seconds - 1
    if extra_time > _LARGEST_EXTRA_TIME:
        yield (
            f"The run needed {extra_time:.2%} more time than the first plan, "
            f"and the limit is {_LARGEST_EXTRA_TIME:.0%}."
        )
    if run.world_speed < _SMALLEST_WORLD_SPEED:
        yield (
            f"The average speed of the 3D world was {run.world_speed:.3f} of real time, "
            f"and the limit is {_SMALLEST_WORLD_SPEED:g}."
        )
    if run.actual.rejected_parts > 0:
        yield f"The run rejected {run.actual.rejected_parts} of its parts, and the limit is 0."
