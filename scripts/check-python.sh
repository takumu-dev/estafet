#!/bin/sh
# Checks the format, the rules and the types of the Python code, and tests it.
set -eu
cd "$(dirname "$0")/.."

uv sync --locked
# mypy permits only one conftest.py in one call. The tests of the CNC and of the launcher need the most
# time, so each of them is alone.
scripts/run-together.sh 4 \
  "uv run --no-sync ruff format --check ." \
  "uv run --no-sync ruff check ." \
  "uv run --no-sync mypy devices/frasmark-m5/src devices/frasmark-m5/tests devices/grumholt-300 devices/ostrimek-t6 common/python common/python-api/src launcher world" \
  "uv run --no-sync mypy devices/trolvanti-v1" \
  "uv run --no-sync pytest launcher" \
  "uv run --no-sync pytest devices/frasmark-m5" \
  "uv run --no-sync pytest --ignore launcher --ignore devices/frasmark-m5"
