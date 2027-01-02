#!/bin/sh
# Does a run with a device that has a problem. The run must end with an error that names this device.
#   scripts/check-failed-device.sh missing check-1     a device is not at its address
#   scripts/check-failed-device.sh no-image check-1    a plugin names a Docker image that is not there
#   scripts/check-failed-device.sh stopped check-1     the program of a device stops during the run
#   scripts/check-failed-device.sh last-move check-1   the storage robot stops during a move in 3D. It
#                                                      ends this move, and the scheduler gets the result
# The last argument is the tag of the images.
set -eu
cd "$(dirname "$0")/.."
case=$1
images=$2
name=$images-$case

log=$(mktemp)
# The launcher finds a factory file from the folder "factories".
factory=runs/$name.yaml
plugin=plugins/$name
run=
clean_up() {
  # The start command removes the containers of the run.
  [ -z "$run" ] || { kill -s TERM "$run" 2>/dev/null && wait "$run"; } || true
  rm -f "$log" "$factory" "runs/.lock-$name" "$plugin/simulated-devices.yaml"
  [ ! -d "$plugin" ] || rmdir "$plugin"
}
trap clean_up EXIT
trap 'exit 130' INT TERM

fail() {
  tail -n 50 "$log" >&2
  echo "check-failed-device: $1" >&2
  exit 1
}

mkdir -p runs
sed 's|http://inspection-1:|http://inspection-9:|' factories/small.yaml >"$factory"

# With a container name in "stopped", this container gets the command "how" after the line "after".
stopped=
expected_step=
case $case in
  missing)
    set -- one-part --fast --factory "../runs/$name"
    expected="The run failed\. inspection-1: .* http://inspection-9:8080 did not answer in 60 seconds"
    ;;
  no-image)
    mkdir -p "$plugin"
    echo "devices: [{ kind: machine, vendor: Acme, model: Eye, image: estafet-none:$images }]" \
      >"$plugin/simulated-devices.yaml"
    sed "s/Okulavo/Acme/; s/model: S2/model: Eye/; s/okulavo/$name/" factories/small.yaml >"$factory"
    set -- one-part --fast --factory "../runs/$name"
    expected="The Docker image estafet-none:$images is not on this computer"
    ;;
  stopped)
    set -- full-run --fast
    stopped=vehicle-1
    how=kill
    after="Step .* started on"
    expected="The run failed\. vehicle-1: The program of vehicle-1 does not answer"
    ;;
  last-move)
    set -- storage --speed 2
    stopped=storage-robot-1
    how=stop
    after="Step 1 of part checked-plate-1 started on storage-robot-1"
    expected_step="Step 1 of part checked-plate-1 is done on storage-robot-1"
    expected="The run failed\. storage-robot-1: "
    ;;
  *) fail "The case $case is unknown." ;;
esac

# Port 0 is a free port of the computer.
./start.sh "$@" --stop-at-end --port 0 --images "$images" --name "$name" >"$log" 2>&1 &
run=$!
if [ -n "$stopped" ]; then
  until grep -q "\"message\":\"$after" "$log"; do
    kill -s 0 "$run" 2>/dev/null || fail "The run ended too early."
    sleep 0.1
  done
  # The run cannot go on without this program, but only the scheduler can end the run with its error.
  docker "$how" "estafet-$name-$stopped-1" >/dev/null
fi
result=0
wait "$run" || result=$?
run=

[ "$result" -eq 1 ] || fail "The run ended with the code $result, and not with the code 1."
for text in "$expected_step" "$expected"; do
  grep -q "$text" "$log" || fail "The log does not have: $text"
done
echo "$case: $(grep -o "$expected[^\"]*" "$log" | tail -n 1)"
