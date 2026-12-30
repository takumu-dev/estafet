"""Writes the comparison of a run as Markdown, for the release notes."""

from estafet_launcher.report.run_result import Outcome, RunResult


def _minutes(outcome: Outcome) -> str:
    return f"{outcome.total_seconds / 60:.1f} minutes"


def comparison(run: RunResult) -> str:
    """Return a table with the first plan, the actual run and the simple rule."""
    outcomes = (run.first_plan, run.actual, run.simple_rule)
    rows = [
        ["", "First plan", "Actual run", "Simple rule"],
        ["Total time", *(_minutes(outcome) for outcome in outcomes)],
        ["Late processes", *(str(outcome.late_processes) for outcome in outcomes)],
        ["Rejected parts", *(str(outcome.rejected_parts) for outcome in outcomes)],
    ]
    # The format check of the repository also applies to the release notes, so the columns are even.
    widths = [max(len(cell) for cell in column) for column in zip(*rows, strict=True)]
    rows.insert(1, ["-" * width for width in widths])
    table = [
        f"| {' | '.join(cell.ljust(width) for cell, width in zip(row, widths, strict=True))} |"
        for row in rows
    ]
    return "\n".join(
        [
            f"Scenario `{run.scenario}`, factory `{run.factory}`, version {run.version}:",
            "",
            *table,
            "",
            f"The average speed of the 3D world was {run.world_speed:.3f} of real time.",
        ]
    )
