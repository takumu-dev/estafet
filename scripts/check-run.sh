#!/bin/sh
# Does one scenario with all programs, as fast as possible and without the 3D world.
#   scripts/check-run.sh bay check-1    the scenario "bay", with the images that have the tag "check-1"
#   scripts/check-run.sh bay check-1 other    the same with the factory file factories/other.yaml
set -eu
cd "$(dirname "$0")/.."
scenario=$1
images=$2
factory=${3:-}

# With this average, a run of 65 minutes (7,800 clock steps) needs less than 2 minutes.
step_limit_ms=15

fail() {
  echo "check-run: $1" >&2
  status=1
}

status=0
expected="The run is done at [0-9.]* seconds"
# What the scheduler must notice during the run.
change=""
case $scenario in
  # The simple rule needs 75 minutes, and the start plan of the solver needs 71.
  full-run) expected="The run is done at 3[78][0-9][0-9]\.[0-9]* seconds" ;;
  # One step takes 300 seconds more than planned.
  late-part)
    expected="The run is done at [3-9][0-9][0-9]\.[0-9]* seconds"
    change="The reason: The part A1 is late at inspection-1"
    ;;
  late-wash) change="The part B1 goes to the reject place: It waited too long between cnc and wash" ;;
  new-part) change="The reason: The part B2 arrived" ;;
  rejected-part) change="The part B1 goes to the reject place: The device inspection-1 rejected it" ;;
  changes) change="The part C1 goes to the reject place: The device inspection-1 rejected it" ;;
esac

log=$(mktemp)
name=$images-$scenario
# No other run has this name, so nobody waits for the lock.
trap 'rm -f "$log" "runs/.lock-$name"' EXIT
# The shell waits for the start command, which removes the containers of the run.
trap 'exit 130' INT TERM

do_run() {
  result=0
  # Port 0 is a free port of the computer.
  ./start.sh "$scenario" ${factory:+--factory "$factory"} --fast --stop-at-end --port 0 \
    --images "$images" --name "$name" >"$log" 2>&1 || result=$?
  if [ "$result" -ne 0 ] || ! grep -q "$expected" "$log"; then
    tail -n 50 "$log" >&2
    fail "$scenario ended with the code $result, and not with the code 0 and: $expected"
    exit 1
  fi
  grep -q "$change" "$log" || fail "$scenario: The log does not have: $change"
  problem="The planner made a plan with an error"
  ! grep "$problem" "$log" >&2 || fail "$scenario: $problem"
  end=$(sed -n 's/.*"message":"\(The run .*\)"}.*/\1/p' "$log")
  step_ms=$(sed -n 's/.*clock steps with an average of \([0-9.]*\) ms.*/\1/p' "$log")
  echo "$scenario: $end One clock step needs $step_ms ms."
}

is_fast() {
  awk -v step="${step_ms:-none}" -v limit="$step_limit_ms" \
    'BEGIN { exit !(step ~ /^[0-9.]+$/ && step + 0 <= limit) }'
}

do_run
if ! is_fast; then
  # A short run has only 100 clock steps. Other checks at the same time can make them slow, so only a
  # run that is slow two times is an error.
  echo "$scenario: This is more than the limit of $step_limit_ms ms, so the run starts again."
  do_run
  is_fast ||
    fail "$scenario: The average clock step needs ${step_ms:-an unknown number of} ms, and the limit is $step_limit_ms ms"
fi

exit "$status"
