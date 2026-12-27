#!/bin/sh
# Checks the format, the rules and the types of the Python code, and tests it.
set -eu
cd "$(dirname "$0")/.."

uv sync --locked
uv run --no-sync ruff format --check .
uv run --no-sync ruff check .
uv run --no-sync mypy arm-grpc cnc-opcua/src cnc-opcua/tests common/python common/python-api/src launcher vehicle world
uv run --no-sync pytest
