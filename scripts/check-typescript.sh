#!/bin/sh
# Builds and tests the TypeScript code, and checks its format and its rules.
set -eu
cd "$(dirname "$0")/.."

pnpm install --frozen-lockfile
pnpm run format:check
pnpm run build
pnpm run lint
pnpm run test
