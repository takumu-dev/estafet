#!/bin/sh
# Checks the format, the rules and the types of the Python code, and tests it.
set -eu
cd "$(dirname "$0")/.."

uv sync --locked
uv run --no-sync ruff format --check .
uv run --no-sync ruff check .
uv run --no-sync mypy common/python
uv run --no-sync pytest
