#!/bin/sh
# Checks the format of the C++ code, builds and tests it with and without the sanitizers, and runs
# clang-tidy. CXX selects the compiler.
set -eu
cd "$(dirname "$0")/.."

uv sync --locked

# Also new files that are not in git yet.
git ls-files -z --cached --others --exclude-standard '*.cpp' '*.hpp' |
  xargs -0 -r uv run --no-sync clang-format --dry-run --Werror

cmake --workflow --preset sanitize
cmake --workflow --preset release

git ls-files -z --cached --others --exclude-standard '*.cpp' |
  xargs -0 -r uv run --no-sync clang-tidy --quiet -p build/sanitize
