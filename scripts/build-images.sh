#!/bin/sh
# Builds the images of all programs with the tag $1. The world $2 is "world" for 3D or "world-fast".
set -eu
cd "$(dirname "$0")/.."
export TAG="$1" WORLD="$2"

# A person sees the progress. Without a person, only the messages of a failed build are interesting.
# A builder that the user selected does not always give its images to Docker.
[ ! -t 2 ] || exec docker buildx bake --load programs
log=$(mktemp)
trap 'rm -f "$log"' EXIT
docker buildx bake --load --progress plain programs >"$log" 2>&1 || {
  cat "$log" >&2
  exit 1
}
