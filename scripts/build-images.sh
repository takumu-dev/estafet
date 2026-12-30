#!/bin/sh
# Builds images with the tag $1: for "world", those of all programs with the 3D world, for "world-fast",
# those of all programs without 3D, and for "factory-editor", only the image of the factory editor.
set -eu
cd "$(dirname "$0")/.."
export TAG="$1"
if [ "$2" = factory-editor ]; then
  target=factory-editor
else
  target=programs
  export WORLD="$2"
fi

# A person sees the progress. Without a person, only the messages of a failed build are interesting.
# A builder that the user selected does not always give its images to Docker.
[ ! -t 2 ] || exec docker buildx bake --load "$target"
log=$(mktemp)
trap 'rm -f "$log"' EXIT
docker buildx bake --load --progress plain "$target" >"$log" 2>&1 || {
  cat "$log" >&2
  exit 1
}
