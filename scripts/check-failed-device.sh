#!/bin/sh
# Does a run with a device that has a problem, as fast as possible and without the 3D world. The run must
# end with an error that names this device.
#   scripts/check-failed-device.sh missing check-1    a device is not at its address
#   scripts/check-failed-device.sh stopped check-1    the program of a device stops during the run
# The last argument is the tag of the images.
set -eu
cd "$(dirname "$0")/.."
case=$1
images=$2
name=$images-$case

log=$(mktemp)
# The launcher finds a factory file from the folder "factories".
factory=runs/$name.yaml
trap 'rm -f "$log" "$factory" "runs/.lock-$name"' EXIT
# The shell waits for the start command, which removes the containers of the run.
trap 'exit 130' INT TERM

fail() {
  tail -n 50 "$log" >&2
  echo "check-failed-device: $1" >&2
  exit 1
}

mkdir -p runs
sed 's|http://inspection-1:|http://inspection-9:|' factories/standard.yaml >"$factory"

case $case in
  missing)
    set -- one-part --factory "../runs/$name"
    expected="The run failed\. inspection-1: .* http://inspection-9:8080 did not answer in 60 seconds"
    ;;
  stopped)
    set -- full-run
    expected="The run failed\. vehicle-1: The program of vehicle-1 does not answer"
    ;;
  *) fail "The case $case is unknown." ;;
esac

# Port 0 is a free port of the computer.
./start.sh "$@" --fast --stop-at-end --port 0 --images "$images" --name "$name" >"$log" 2>&1 &
run=$!
if [ "$case" = stopped ]; then
  until grep -q '"message":"Step .* started on' "$log"; do
    kill -s 0 "$run" 2>/dev/null || fail "The run ended before its first step."
    sleep 0.1
  done
  # Without this program the run cannot go on, but only the scheduler can end the run with its error.
  docker kill "estafet-$name-vehicle-1-1" >/dev/null
fi
result=0
wait "$run" || result=$?

[ "$result" -eq 1 ] || fail "The run ended with the code $result, and not with the code 1."
grep -q "$expected" "$log" || fail "The log does not have: $expected"
echo "$case: $(sed -n 's/.*"message":"\(The run failed.*\)"}.*/\1/p' "$log")"
