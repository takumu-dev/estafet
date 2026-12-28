#!/bin/sh
# Runs all checks at the same time, as the automatic checks do for each pull request. The output of a
# check comes when the check ends.
set -eu
cd "$(dirname "$0")/.."

scripts/run-together.sh 7 \
  scripts/check-repository.sh \
  scripts/check-commits.sh \
  scripts/check-typescript.sh \
  scripts/check-csharp.sh \
  scripts/check-python.sh \
  scripts/check-cpp.sh \
  scripts/check-runs.sh
echo "All checks passed."
