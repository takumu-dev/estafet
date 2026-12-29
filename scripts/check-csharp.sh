#!/bin/sh
# Builds and tests the C# code, and checks its format.
set -eu
cd "$(dirname "$0")/.."

export DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1

dotnet restore --locked-mode
scripts/run-together.sh 3 \
  "dotnet format --no-restore --verify-no-changes" \
  "dotnet build --no-restore --configuration Release" \
  "docker build --target scheduler-base --tag estafet-scheduler-base ."

# With the time limit, a test that waits without an end is an error.
#
# This command skips the tests of the ROS 2 plugin on a computer without ROS 2. The second command does
# them in the image of the scheduler. They have no network, and a skipped test is an error.
ros_tests=Estafet.Scheduler.Plugins.Brontavel.Tests
scripts/run-together.sh 2 \
  "dotnet test --no-build --configuration Release --timeout 10m" \
  "docker run --rm --init --network none --tmpfs /tmp --volume '$PWD:/source:ro' \
    estafet-scheduler-base \
    dotnet '/source/scheduler/tests/$ros_tests/bin/Release/net10.0/$ros_tests.dll' \
    -parallel none -failSkips"
