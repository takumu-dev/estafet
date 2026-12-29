#!/bin/sh
# Starts one run of the factory with all its programs, or the factory editor. Ctrl+C stops it.
set -eu
cd "$(dirname "$0")"

usage() {
  cat <<'END'
Usage: ./start.sh [scenario] [options]
       ./start.sh --edit [--port NUMBER] [--images TAG]

  scenario          The name of a file in scenarios/, without .yaml. Default: one-part
  --factory NAME    A file in factories/, in place of the one that the scenario uses
  --seed NUMBER     The start value for all random numbers. Default: 1
  --port NUMBER     The port of the web page on this computer. Default: 8080
  --window          Also opens the 3D window of Gazebo
  --speed NUMBER    The speed of the 3D world, from 1 (real time) to 2. Default: 1
  --fast            Calculates the movements, without 3D. A run of one hour needs less than 2 minutes
  --stop-at-end     Stops when the run ends, or when a device does not answer at the start. The exit
                    code is 0 only when the run is complete
  --name NAME       The name of the run. Runs with different names can be active at the same time
  --images TAG      Uses the images with this tag, and does not build them
  --edit            Starts the factory editor in place of a run, without Gazebo. In its web page,
                    people make and change the files in factories/. Its default port is 8081
END
}

fail() {
  echo "$1" >&2
  exit 1
}

scenario=
port=
edit=
window=
fast=
stop_at_end=false
name=
images=
# The other options go to the launcher, which writes the files of the run.
factory=
seed=
speed=
while [ $# -gt 0 ]; do
  case $1 in
    --factory | --seed | --speed | --port | --name | --images)
      [ $# -ge 2 ] || fail "The option $1 needs a value."
      case $1 in
        --factory) factory=$2 ;;
        --seed) seed=$2 ;;
        --speed) speed=$2 ;;
        --port) port=$2 ;;
        --name) name=$2 ;;
        --images) images=$2 ;;
      esac
      shift
      ;;
    --edit) edit=yes ;;
    --window) window=yes ;;
    --fast) fast=yes ;;
    --stop-at-end) stop_at_end=true ;;
    --help) usage && exit 0 ;;
    -*) usage >&2 && fail "The option $1 is unknown." ;;
    *) scenario=$1 ;;
  esac
  shift
done

[ -z "$fast" ] || [ -z "$window" ] || fail "A fast run has no 3D window."
[ -z "$fast" ] || [ -z "$speed" ] || fail "A fast run has no speed. It is always as fast as possible."

case $name in
  -* | *[!a-z0-9-]*) fail "The name of a run has only small letters, digits and hyphens." ;;
esac

docker compose version >/dev/null 2>&1 || fail "This command needs Docker with Docker Compose."

if [ -n "$edit" ]; then
  [ -z "$scenario$factory$seed$speed$window$fast$name" ] && [ "$stop_at_end" = false ] ||
    fail "The factory editor has only the options --port and --images."
  port=${port:-8081}
  if [ -z "$images" ]; then
    images=local
    echo "Building the factory editor ..."
    scripts/build-images.sh "$images" factory-editor
  fi
  # Only this computer can open the page, and the editor can write only in the folder of the factories.
  exec docker run --rm --user "$(id -u):$(id -g)" --publish "127.0.0.1:$port:8080" \
    --read-only --cap-drop ALL --security-opt no-new-privileges \
    --volume "$PWD:/estafet:ro" --volume "$PWD/factories:/estafet/factories" \
    "estafet-factory-editor:$images" --url "http://localhost:$port"
fi

scenario=${scenario:-one-part}
port=${port:-8080}
seed=${seed:-1}
project=estafet${name:+-$name}
[ -z "$(docker compose ls --quiet --filter "name=^$project$")" ] ||
  fail "A run is active. Stop it first with: docker compose --project-name $project down"
# The builds take some time. The lock stops a second start during that time.
mkdir -p runs
exec 9>"runs/.lock${name:+-$name}"
flock --nonblock 9 || fail "A different start command is active. Stop it first with Ctrl+C."
if [ -n "$fast" ]; then
  world=world-fast
else
  world=world
  graphics=$(find /dev/dri -name 'renderD*' 2>/dev/null | head -n 1)
  [ -n "$graphics" ] || fail "Gazebo needs a graphics processor, and /dev/dri has none."
  ESTAFET_GRAPHICS_GROUP=$(stat -c %g "$graphics")
  export ESTAFET_GRAPHICS_GROUP
fi

if [ -z "$images" ]; then
  images=local
  echo "Building the images ..."
  scripts/build-images.sh "$images" "$world"
fi

version=$(cat VERSION)
if commit=$(git describe --always --exclude '*' --dirty 2>/dev/null); then
  version=$version+$commit
fi
run=$(date +%Y%m%d-%H%M%S)-${name:-$scenario}
folder=$PWD/runs/$run
# All runs share the order numbers, because a device can remember the orders of an earlier run.
mkdir -p "$folder" runs/.order-numbers plugins

ESTAFET_TAG=$images
ESTAFET_USER=$(id -u):$(id -g)
ESTAFET_HISTORY=$folder
ESTAFET_NUMBERS=$PWD/runs/.order-numbers
ESTAFET_PLUGINS=$PWD/plugins
ESTAFET_STOP_AT_END=$stop_at_end
ESTAFET_PORT=$port
export ESTAFET_TAG ESTAFET_USER ESTAFET_HISTORY ESTAFET_NUMBERS ESTAFET_PLUGINS ESTAFET_STOP_AT_END ESTAFET_PORT

docker run --rm --user "$ESTAFET_USER" --network none \
  --volume "$PWD:/estafet:ro" --volume "$folder:/output" "estafet-launcher:$ESTAFET_TAG" \
  "$scenario" ${factory:+--factory "$factory"} --run "$run" --version "$version" --seed "$seed" \
  ${fast:+--fast} ${speed:+--speed "$speed"} --root /estafet --output /output || {
  rmdir "$folder"
  exit 1
}

compose() {
  docker compose --project-name "$project" --file "$folder/compose.yaml" ${window:+--profile window} "$@"
}

# The run saves the ID of each image, because a name can get a new image later.
compose config --images | sort -u | while read -r image; do
  docker image inspect --format "{{.Id}}  $image" "$image" 2>/dev/null >>"$folder/images.txt" ||
    fail "The Docker image $image is not on this computer. Build it, or get it from the people who \
made the plugin. The start command downloads nothing."
done || exit 1

logs=
stop() {
  trap '' INT TERM
  # The scheduler refuses a wrong file or setting with one sentence, and all its log lines are JSON.
  # The sentence comes again at the end, because the programs write many lines while they stop.
  refusal=$(compose logs --no-log-prefix --tail 1 scheduler 2>/dev/null | grep -v '^{' || true)
  echo "Stopping. An active order ends first."
  compose down
  # The programs also write log lines while they stop. After the last one, the log ends by itself.
  [ -z "$logs" ] || wait "$logs" || true
  echo "The run is in $folder"
  [ -z "$refusal" ] || echo "$refusal" >&2
}

fail_start() {
  compose logs --tail 20 >&2
  stop
  exit 1
}
trap 'stop; [ "$stop_at_end" = false ] || exit 130; exit 0' INT TERM

if [ "$stop_at_end" = true ]; then
  # Only the scheduler ends the run. The scheduler notices when another program ends too early, and
  # people can close the window.
  compose up --detach 9>&- || fail_start
  compose logs --follow 9>&- &
  logs=$!
  result=0
  # The exit code of the scheduler shows the result of the run. The shell stops the run immediately
  # after a signal only when the command is in the background.
  compose wait scheduler >/dev/null 9>&- &
  wait $! || result=$?
  stop
  exit "$result"
fi

compose up --detach --wait || fail_start
echo "The run $run is active. The web page is http://localhost:$port"
compose logs --follow 9>&- || true
stop
