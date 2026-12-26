#!/bin/sh
# Runs all checks, as the automatic checks do for each pull request.
set -eu
cd "$(dirname "$0")"

./check-repository.sh
./check-commits.sh
./check-csharp.sh
./check-python.sh
./check-cpp.sh
./check-typescript.sh
./check-runs.sh
echo "All checks passed."
