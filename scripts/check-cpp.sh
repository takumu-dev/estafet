#!/bin/sh
# Checks the format of the C++ code, builds and tests it with and without the sanitizers, and runs
# clang-tidy. The compiler, ROS 2 and the libraries are in a Docker image, so this needs only Docker.
set -eu
cd "$(dirname "$0")/.."

docker build --target cpp-tools --tag estafet-cpp-tools .

work=build/cpp
# Here ccache keeps the results of the compiler, also for a different copy of the repository. It uses a
# result again only when the compiler, its options and all files that it reads are the same.
cache=${XDG_CACHE_HOME:-$HOME/.cache}/estafet/ccache
mkdir -p "$work/home" "$cache"
# Also new files that are not in git yet. The container cannot always see the git folder.
git ls-files -z --cached --others --exclude-standard '*.cpp' '*.hpp' >"$work/files"
git ls-files -z --cached --others --exclude-standard '*.cpp' >"$work/sources"

# The folder has the same path in the container, so that messages show the correct files. Tests of
# ROS 2 programs stay inside the container. The build uses all processors for a long time, so the
# programs of the other checks get their time first.
docker run --rm --init --cpu-shares 128 \
  --user "$(id -u):$(id -g)" \
  --volume "$PWD:$PWD" --workdir "$PWD" \
  --env HOME="$PWD/$work/home" \
  --volume "$cache:/ccache" --env CCACHE_DIR=/ccache --env CMAKE_CXX_COMPILER_LAUNCHER=ccache \
  --env CCACHE_BASEDIR="$PWD" --env CCACHE_NOHASHDIR=1 --env CCACHE_MAXSIZE=2G \
  --env UV_PROJECT_ENVIRONMENT="$PWD/$work/venv" \
  --env UV_PYTHON=/usr/bin/python3 --env UV_PYTHON_DOWNLOADS=never \
  --env ROS_AUTOMATIC_DISCOVERY_RANGE=LOCALHOST \
  --env CMAKE_PREFIX_PATH="$PWD/$work/interfaces" \
  estafet-cpp-tools sh -eu -c '
    uv sync --locked --only-group cpp
    xargs -0 -r uv run --no-sync clang-format --dry-run --Werror <"$0/files"

    scripts/build-arm-interfaces.sh "$0/interfaces"
    export LD_LIBRARY_PATH="$PWD/$0/interfaces/lib:$LD_LIBRARY_PATH"
    # The two builds have different ROS 2 domains, so their tests do not get the messages of the other
    # one. More compilers at the same time need too much memory.
    processors=$(nproc)
    CMAKE_BUILD_PARALLEL_LEVEL=$(((processors + 1) / 2)) scripts/run-together.sh 2 \
      "ROS_DOMAIN_ID=1 cmake --workflow --preset sanitize" \
      "ROS_DOMAIN_ID=2 cmake --workflow --preset release"

    ccache --show-stats
    sed -z "s|^|uv run --no-sync clang-tidy --quiet -p build/sanitize |" "$0/sources" |
      xargs -0 -r scripts/run-together.sh "$processors"
  ' "$work"
