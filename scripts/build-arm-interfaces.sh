#!/bin/sh
# Builds the ROS 2 package of api/arm-ros2 and installs it into the folder $1. Needs ROS 2.
set -eu
target=$(realpath -m "$1")
cd "$(dirname "$0")/.."

build=$(mktemp -d)
trap 'rm -rf "$build"' EXIT
cmake -G Ninja -S api/arm-ros2/estafet_arm_interfaces -B "$build" \
  -DCMAKE_BUILD_TYPE=Release -DBUILD_TESTING=OFF -DCMAKE_INSTALL_PREFIX="$target"
cmake --build "$build" --target install
