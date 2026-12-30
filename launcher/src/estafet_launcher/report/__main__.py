"""Shows the report of a complete run in 3D, and fails when it is not good enough for a release."""

import argparse
import sys
from pathlib import Path

from estafet_launcher.input_files import FileProblems
from estafet_launcher.report.markdown import comparison
from estafet_launcher.report.release_rules import problems_of
from estafet_launcher.report.run_folder import LOG_FILE, read_run


def main(arguments: list[str] | None = None) -> int:
    """Show the report. Return the exit code."""
    parser = argparse.ArgumentParser(prog="estafet-report", description=__doc__)
    parser.add_argument(
        "folder",
        type=Path,
        help=f"the folder of the run, with the output of start.sh in {LOG_FILE}",
    )
    options = parser.parse_args(arguments)

    run = read_run(options.folder)
    if isinstance(run, FileProblems):
        problems = run.problems
    else:
        print(comparison(run))  # noqa: T201 - this is the output of the command
        problems = tuple(problems_of(run))
    for problem in problems:
        print(problem, file=sys.stderr)  # noqa: T201 - this is the output of the command
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())
