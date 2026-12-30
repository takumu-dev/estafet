"""What must be correct in a run in 3D before a release."""

from collections.abc import Iterator

from estafet_launcher.report.run_result import RunResult

_LARGEST_EXTRA_TIME = 0.10
# The clock of the 3D world does not wait for the programs. A slower world hides that they are late.
_SMALLEST_WORLD_SPEED = 0.95


def problems_of(run: RunResult) -> Iterator[str]:
    """Return one sentence for each reason why the run is not good enough for a release."""
    if run.version.endswith("-dirty"):
        yield f"The version {run.version} has changes that are in no commit."
    for error in run.planner_errors:
        yield f"The planner made a plan with an error: {error}"
    if not run.is_search_complete:
        yield (
            "The computer was too slow for the full search of the first plan, "
            "so this plan is not correct for a comparison."
        )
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
