#!/bin/sh
# Starts one run of the factory with all its programs. Ctrl+C stops the run.
set -eu
cd "$(dirname "$0")"

usage() {
  cat <<'END'
Usage: ./start.sh [scenario] [options]

  scenario          The name of a file in scenarios/, without .yaml. Default: one-part
  --factory NAME    A file in factories/, in place of the one that the scenario uses
  --seed NUMBER     The start value for all random numbers. Default: 1
  --port NUMBER     The port of the web page on this computer. Default: 8080
  --window          Also opens the 3D window of Gazebo
END
}

fail() {
  echo "$1" >&2
  exit 1
}

scenario=one-part
port=8080
window=
# The other options go to the launcher, which writes the files of the run.
factory=
seed=1
while [ $# -gt 0 ]; do
  case $1 in
    --factory | --seed | --port)
      [ $# -ge 2 ] || fail "The option $1 needs a value."
      case $1 in
        --factory) factory=$2 ;;
        --seed) seed=$2 ;;
        --port) port=$2 ;;
      esac
      shift
      ;;
    --window) window=yes ;;
    --help) usage && exit 0 ;;
    -*) usage >&2 && fail "The option $1 is unknown." ;;
    *) scenario=$1 ;;
  esac
  shift
done

docker compose version >/dev/null 2>&1 || fail "This command needs Docker with Docker Compose."
[ -z "$(docker compose ls --quiet --filter name=^estafet$)" ] ||
  fail "A run is active. Stop it first with: docker compose --project-name estafet down"
# The builds take some time. The lock stops a second start during that time.
mkdir -p runs
exec 9>runs/.lock
flock --nonblock 9 || fail "A different start command is active. Stop it first with Ctrl+C."
graphics=$(find /dev/dri -name 'renderD*' 2>/dev/null | head -n 1)
[ -n "$graphics" ] || fail "Gazebo needs a graphics processor, and /dev/dri has none."

for program in launcher world arm-grpc inspection scheduler; do
  echo "Building $program ..."
  docker build --quiet --target "$program" --tag "estafet-$program:local" . >/dev/null
done

version=$(cat VERSION)
if commit=$(git describe --always --exclude '*' --dirty 2>/dev/null); then
  version=$version+$commit
fi
run=$(date +%Y%m%d-%H%M%S)-$scenario
folder=$PWD/runs/$run
mkdir -p "$folder"

ESTAFET_TAG=local
ESTAFET_USER=$(id -u):$(id -g)
ESTAFET_GRAPHICS_GROUP=$(stat -c %g "$graphics")
ESTAFET_HISTORY=$folder
ESTAFET_PORT=$port
export ESTAFET_TAG ESTAFET_USER ESTAFET_GRAPHICS_GROUP ESTAFET_HISTORY ESTAFET_PORT

docker run --rm --user "$ESTAFET_USER" --network none \
  --volume "$PWD:/estafet:ro" --volume "$folder:/output" "estafet-launcher:$ESTAFET_TAG" \
  "$scenario" ${factory:+--factory "$factory"} --run "$run" --version "$version" --seed "$seed" \
  --root /estafet --output /output || {
  rmdir "$folder"
  exit 1
}

compose() {
  docker compose --file "$folder/compose.yaml" ${window:+--profile window} "$@"
}

stop() {
  trap '' INT TERM
  echo "Stopping. An active order ends first."
  compose down
  echo "The run is in $folder"
}
trap 'stop; exit 0' INT TERM

if ! compose up --detach --wait; then
  compose logs --tail 20 >&2
  stop
  exit 1
fi
echo "The run $run is active. The web page is http://localhost:$port"
compose logs --follow 9>&- || true
stop
