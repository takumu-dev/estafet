#!/bin/sh
# Builds and tests the C# code, and checks its format.
set -eu
cd "$(dirname "$0")/.."

export DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1

dotnet restore --locked-mode
dotnet format --no-restore --verify-no-changes
dotnet build --no-restore --configuration Release
# With the time limit, a test that waits without an end is an error.
dotnet test --no-build --configuration Release --timeout 10m

# The tests above skip the tests of the ROS 2 plugin on a computer without ROS 2. Here they are in the
# image of the scheduler. They have no network, and a skipped test is an error.
docker build --target scheduler-base --tag estafet-scheduler-base .
tests=Estafet.Scheduler.Plugins.ArmRos2.Tests
docker run --rm --init --network none --tmpfs /tmp --volume "$PWD:/source:ro" \
  estafet-scheduler-base \
  dotnet "/source/scheduler/tests/$tests/bin/Release/net10.0/$tests.dll" -parallel none -failSkips
