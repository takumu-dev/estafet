#!/bin/sh
# Checks the format of the C++ code, builds and tests it with and without the sanitizers, and runs
# clang-tidy. The compiler, ROS 2 and the libraries are in a Docker image, so this needs only Docker.
set -eu
cd "$(dirname "$0")/.."

docker build --target cpp-tools --tag estafet-cpp-tools .

work=build/cpp
mkdir -p "$work/home"
# Also new files that are not in git yet. The container cannot always see the git folder.
git ls-files -z --cached --others --exclude-standard '*.cpp' '*.hpp' >"$work/files"
git ls-files -z --cached --others --exclude-standard '*.cpp' >"$work/sources"

# The folder has the same path in the container, so that messages show the correct files. Tests of
# ROS 2 programs stay inside the container.
docker run --rm --init \
  --user "$(id -u):$(id -g)" \
  --volume "$PWD:$PWD" --workdir "$PWD" \
  --env HOME="$PWD/$work/home" \
  --env UV_PROJECT_ENVIRONMENT="$PWD/$work/venv" \
  --env UV_PYTHON=/usr/bin/python3 --env UV_PYTHON_DOWNLOADS=never \
  --env ROS_AUTOMATIC_DISCOVERY_RANGE=LOCALHOST \
  --env CMAKE_PREFIX_PATH="$PWD/$work/interfaces" \
  estafet-cpp-tools sh -eu -c '
    uv sync --locked --only-group cpp
    xargs -0 -r uv run --no-sync clang-format --dry-run --Werror <"$0/files"

    scripts/build-arm-interfaces.sh "$0/interfaces"
    export LD_LIBRARY_PATH="$PWD/$0/interfaces/lib:$LD_LIBRARY_PATH"
    cmake --workflow --preset sanitize
    cmake --workflow --preset release

    xargs -0 -r uv run --no-sync clang-tidy --quiet -p build/sanitize <"$0/sources"
  ' "$work"
