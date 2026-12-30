#!/bin/sh
# Runs all checks, as the automatic checks do for each pull request. The output of a check comes when
# the check ends.
set -eu
cd "$(dirname "$0")/.."

# More work at the same time does not make this faster: with all processors active, a laptop makes each
# of them much slower, and the tests and the fast runs then miss their time limits. Thus only two checks
# are active together, and the C++ compiler does not use all processors.
export JOBS=4
# This program takes the place of the shell, so that each stop of this script also stops the checks.
exec scripts/run-together.sh 2 \
  scripts/check-repository.sh \
  scripts/check-commits.sh \
  scripts/check-typescript.sh \
  scripts/check-python.sh \
  scripts/check-runs.sh \
  scripts/check-cpp.sh \
  scripts/check-csharp.sh \
  scripts/check-plugin-kit.sh
