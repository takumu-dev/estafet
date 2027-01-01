#!/bin/sh
# Does each scenario with all programs, as fast as possible and without the 3D world, and the runs in which
# a device has a problem or a program is too slow, and checks the edit mode. This needs only Docker with Docker Compose and Buildx,
# and curl.
set -eu
cd "$(dirname "$0")/.."

# With more runs at the same time, each clock step is slower, and all runs together do not end earlier.
runs_together=3

# All runs use the same images. Other runs on this computer can build new images at the same time, so
# these ones have their own tag.
images=check-$$
remove_images() {
  # The layers stay in the cache of Docker, so the next build is fast.
  docker image ls --quiet --filter "reference=estafet-*:$images" --format '{{.Repository}}:{{.Tag}}' |
    xargs -r docker image rm >/dev/null
}
trap remove_images EXIT
trap 'exit 130' INT TERM
scripts/build-images.sh "$images" world-fast
scripts/build-images.sh "$images" factory-editor

# These runs wait most of their time, so they start first and use little of the processors.
for case in missing no-image stopped; do
  set -- "$@" "scripts/check-failed-device.sh $case $images"
done
for file in scenarios/*.yaml; do
  set -- "$@" "scripts/check-run.sh $(basename "$file" .yaml) $images"
done
set -- "$@" "scripts/check-slow-run.sh $images"
set -- "$@" "scripts/check-problem.sh $images"
set -- "$@" "scripts/check-editor.sh $images"
scripts/run-together.sh "$runs_together" "$@"
