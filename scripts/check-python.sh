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
  "uv run --no-sync mypy arm-grpc arm-text cnc-opcua/src cnc-opcua/tests common/python common/python-api/src launcher world" \
  "uv run --no-sync mypy vehicle" \
  "uv run --no-sync pytest launcher" \
  "uv run --no-sync pytest cnc-opcua" \
  "uv run --no-sync pytest --ignore launcher --ignore cnc-opcua"
