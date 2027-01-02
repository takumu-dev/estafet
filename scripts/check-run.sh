#!/bin/sh
# Does one scenario with all programs, as fast as possible and without the 3D world.
#   scripts/check-run.sh bay check-1    the scenario "bay", with the images that have the tag "check-1"
#   scripts/check-run.sh bay check-1 other    the same with the factory file factories/other.yaml
#   scripts/check-run.sh bay check-1 other second    also with the name "second", so that it can be active
#                                                    at the same time as the first one
set -eu
cd "$(dirname "$0")/.."
scenario=$1
images=$2
factory=${3:-}
run=${4:-$scenario}

fail() {
  echo "check-run: $1" >&2
  status=1
}

status=0
expected="The run is done at [0-9.]* seconds"
# What the scheduler must notice during the run.
change=""
case $scenario in
  # The plan of the solver needs 63.5 minutes, and the simple rule needs 98.5.
  full-run) expected="The run is done at 3[78][0-9][0-9]\.[0-9]* seconds" ;;
  # One step takes 300 seconds more than planned.
  late-part)
    expected="The run is done at [3-9][0-9][0-9]\.[0-9]* seconds"
    change="The reason: The part checked-plate-1 is late at inspection-1"
    ;;
  late-wash) change="The part washed-block-1 goes to the reject place: It waited too long between cnc and wash" ;;
  new-part) change="The reason: The part checked-block-2 arrived" ;;
  rejected-part) change="The part checked-block-1 goes to the reject place: The device inspection-1 rejected it" ;;
  changes) change="The part head-1 goes to the reject place: The device inspection-1 rejected it" ;;
esac

log=$(mktemp)
waits=$(mktemp)
name=$images-$run
# No other run has this name, so nobody waits for the lock.
trap 'rm -f "$log" "$waits" "runs/.lock-$name"' EXIT
# The shell waits for the start command, which removes the containers of the run.
trap 'exit 130' INT TERM

# The programs of the run are in their own control group, which measures their waits. Linux keeps an empty
# group until the next start of the computer, so its name has no tag of the images. Thus two checks at the same
# time can count the waits of both. A hyphen in the name makes a group in a group.
control_group=estafet-$(echo "$run" | tr - _).slice
ESTAFET_CONTROL_GROUP=$control_group
export ESTAFET_CONTROL_GROUP

do_run() {
  result=0
  : >"$log"
  scripts/processor-waits.sh "/sys/fs/cgroup/estafet.slice/$control_group" "$log" >"$waits" &
  watcher=$!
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
  wait "$watcher"
  is_fast=yes
  step=$(scripts/check-clock-step.sh "$log" "$(cat "$waits")") || is_fast=no
  echo "$scenario: $end $step"
}

do_run
if [ "$is_fast" = no ]; then
  # A short run has only 100 clock steps, so only a run that is slow two times is an error.
  echo "$scenario: The clock steps are too slow, so the run starts again."
  do_run
  [ "$is_fast" = yes ] || fail "$scenario: The clock steps are too slow. $step"
fi

exit "$status"
