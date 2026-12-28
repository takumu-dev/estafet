#!/bin/sh
# Runs all checks, as the automatic checks do for each pull request. The output of a check comes when
# the check ends.
set -eu
cd "$(dirname "$0")/.."
# The shell waits for the active checks, which stop at the same signal.
trap 'exit 130' INT TERM

status=0
# The fast runs and the tests have limits for their time. Thus they are not at the same time as the C++
# compiler, which uses all processors.
scripts/run-together.sh 5 \
  scripts/check-repository.sh \
  scripts/check-commits.sh \
  scripts/check-typescript.sh \
  scripts/check-runs.sh \
  scripts/check-python.sh || status=1
scripts/run-together.sh 2 scripts/check-csharp.sh scripts/check-cpp.sh || status=1

[ "$status" -eq 0 ] || {
  echo "A check failed. The lines that start with \"Failed\" have its name." >&2
  exit 1
}
echo "All checks passed."
