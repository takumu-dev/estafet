#!/bin/sh
# Builds the plugin development kit: the NuGet packages for the people who write a plugin, and the
# project template. docs/plugin-guide.md explains how to use them. This needs the .NET SDK.
set -eu
cd "$(dirname "$0")/.."
kit=$PWD/build/plugin-kit

export DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1

rm -rf "$kit"
for project in \
  scheduler/src/Estafet.Scheduler.Plugins \
  scheduler/src/Estafet.Scheduler.Plugins.Testing \
  scheduler/src/Estafet.Scheduler.GrpcConnections \
  scheduler/src/Estafet.Scheduler.RestConnections \
  scheduler/src/Estafet.Scheduler.TcpConnections \
  plugin-kit; do
  # Its own build folder, because a different command can build the same projects at the same time.
  dotnet pack "$project" --output "$kit" --artifacts-path build/plugin-kit-work --verbosity quiet
done

# NuGet keeps a copy of each package, and does not look for a new one with the same version.
copies=$(dotnet nuget locals global-packages --list | sed 's/^global-packages: //')
for package in "$kit"/*.nupkg; do
  name_and_version=$(basename "$package" .nupkg | tr '[:upper:]' '[:lower:]')
  version=$(echo "$name_and_version" | grep -Eo '[0-9]+\.[0-9]+\.[0-9]+$')
  rm -rf "${copies:?}/${name_and_version%."$version"}/$version"
done
echo "The plugin development kit is in $kit"
