#!/bin/sh
# Uses the plugin development kit as the people do who write a plugin. The example plugin passes its
# tests and does a run from the plugin folder, and a new plugin from the template passes its tests and
# makes a package. This needs the .NET SDK, and Docker with Docker Compose and Buildx.
set -eu
cd "$(dirname "$0")/.."

export DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1

fail() {
  echo "check-plugin-kit: $1" >&2
  exit 1
}

# The folder must have the name of the plugin, so this check cannot use a different one.
plugin=$PWD/plugins/acme
[ ! -e "$plugin" ] || fail "The check needs the folder plugins/acme. Move your files away from there."

images=check-kit-$$
work=$PWD/build/plugin-kit-check
factory=runs/$images.yaml
clean_up() {
  rm -rf "$plugin" "$work" "$factory"
  # The layers stay in the cache of Docker, so the next build is fast.
  docker image ls --filter "reference=*:$images" --format '{{.Repository}}:{{.Tag}}' |
    xargs -r docker image rm >/dev/null
}
trap clean_up EXIT
trap 'exit 130' INT TERM
rm -rf "$work"
mkdir -p "$work" runs
# The rules for the code of this repository must not have an effect on the new plugin.
echo "root = true" >"$work/.editorconfig"

scripts/build-plugin-kit.sh
kit=$PWD/build/plugin-kit

# Restores, builds and tests the plugin in the folder $1. The packages of the kit do not go into the
# folder that all projects of this computer share, because a different check can have the same version.
shared=$(dotnet nuget locals global-packages --list | sed 's/^global-packages: //')
check_plugin() (
  cd "$1"
  dotnet restore "-p:RestorePackagesPath=$work/packages" "-p:RestoreFallbackFolders=$shared"
  dotnet build --no-restore -warnaserror
  dotnet test --no-build --timeout 5m
)

echo "The example plugin:"
check_plugin plugin-kit/example
(
  cd plugin-kit/example
  dotnet format --no-restore --verify-no-changes
  dotnet publish src/Acme.Estafet --no-restore --output "$plugin"
  dotnet publish device --no-restore --output device/build
  docker build --quiet --tag "acme-eye-1:$images" device
)
sed -i "s/acme-eye-1:1.0/acme-eye-1:$images/" "$plugin/simulated-devices.yaml"
sed 's/Okulavo/Acme/; s/model: S2/model: Eye 1/; s/okulavo/acme/' factories/standard.yaml >"$factory"
grep -q "plugin: acme" "$factory" || fail "The factory file does not use the example plugin."
scripts/build-images.sh "$images" world-fast
scripts/check-run.sh one-part "$images" "../runs/$images"
# In this scenario, the machine finds a part that is not good.
scripts/check-run.sh rejected-part "$images" "../runs/$images"
# The machine of the plugin asks the world program for the problems of the web page.
scripts/check-problem.sh "$images" "../runs/$images"

echo "A new plugin from the template:"
new=$work/norvell
hive=$work/templates
dotnet new install "$kit"/Estafet.Scheduler.Plugins.Template.*.nupkg --debug:custom-hive "$hive"
dotnet new estafet-plugin --name Norvell --kit "$kit" --output "$new" --debug:custom-hive "$hive"
! grep -ri acme "$new" || fail "The new plugin has the name of the example (see the lines above)."
check_plugin "$new"
dotnet publish "$new/device" --no-restore --output "$new/device/build"
dotnet pack "$new/src/Norvell.Estafet" --no-restore --output "$new/build" -p:Version=0.1.0
[ -e "$new/build/Norvell.Estafet.0.1.0.nupkg" ] || fail "The new plugin made no package."
