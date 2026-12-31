#!/bin/sh
# Checks the format of the C++ code, builds and tests it with and without the sanitizers, and runs
# clang-tidy. The compiler, ROS 2, Gazebo and the libraries are in a Docker image, so this needs only
# Docker.
#   JOBS=4 scripts/check-cpp.sh    has 4 compilers at the same time, and not one for each processor
set -eu
cd "$(dirname "$0")/.."

docker build --target cpp-checks --tag estafet-cpp-checks .

work=build/cpp
# Here ccache keeps the results of the compiler, also for a different copy of the repository. It uses a
# result again only when the compiler, its options and all files that it reads are the same.
cache=${XDG_CACHE_HOME:-$HOME/.cache}/estafet/ccache
mkdir -p "$work/home" "$cache"
# Also new files that are not in git yet. The container cannot always see the git folder.
git ls-files -z --cached --others --exclude-standard '*.cpp' '*.hpp' >"$work/files"
git ls-files -z --cached --others --exclude-standard '*.cpp' >"$work/sources"

# The folder has the same path in the container, so that messages show the correct files. Tests of
# ROS 2 programs and of Gazebo stay inside the container.
docker run --rm --init \
  --user "$(id -u):$(id -g)" \
  --volume "$PWD:$PWD" --workdir "$PWD" \
  --env HOME="$PWD/$work/home" --env JOBS="${JOBS:-$(nproc)}" \
  --volume "$cache:/ccache" --env CCACHE_DIR=/ccache --env CMAKE_CXX_COMPILER_LAUNCHER=ccache \
  --env CCACHE_BASEDIR="$PWD" --env CCACHE_NOHASHDIR=1 --env CCACHE_MAXSIZE=2G \
  --env UV_PROJECT_ENVIRONMENT="$PWD/$work/venv" \
  --env UV_PYTHON=/usr/bin/python3 --env UV_PYTHON_DOWNLOADS=never \
  --env ROS_AUTOMATIC_DISCOVERY_RANGE=LOCALHOST --env GZ_IP=127.0.0.1 \
  --env LSAN_OPTIONS="suppressions=$PWD/world/part-locks/tests/gazebo_leaks.supp" \
  --env CMAKE_PREFIX_PATH="$PWD/$work/interfaces" \
  estafet-cpp-checks sh -eu -c '
    uv sync --locked --only-group cpp
    xargs -0 -r uv run --no-sync clang-format --dry-run --Werror <"$0/files"

    scripts/build-arm-interfaces.sh "$0/interfaces"
    export LD_LIBRARY_PATH="$PWD/$0/interfaces/lib:$LD_LIBRARY_PATH"
    # The two builds have different ROS 2 domains and Gazebo partitions, so their tests do not get the
    # messages of the other one. Each build has half of the compilers.
    CMAKE_BUILD_PARALLEL_LEVEL=$(((JOBS + 1) / 2)) scripts/run-together.sh 2 \
      "ROS_DOMAIN_ID=1 GZ_PARTITION=sanitize cmake --workflow --preset sanitize" \
      "ROS_DOMAIN_ID=2 GZ_PARTITION=release cmake --workflow --preset release"

    ccache --show-stats
    sed -z "s|^|uv run --no-sync clang-tidy --quiet -p build/sanitize |" "$0/sources" |
      xargs -0 -r scripts/run-together.sh "$JOBS"
  ' "$work"
