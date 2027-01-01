#!/bin/sh
# Tests scripts/check-clock-step.sh and scripts/processor-waits.sh, without a run.
set -eu
cd "$(dirname "$0")"

work=$(mktemp -d)
watcher=
trap '[ -z "$watcher" ] || kill "$watcher" 2>/dev/null || true; rm -rf "$work"' EXIT

fail() {
  echo "test-clock-step: $1" >&2
  exit 1
}

log() {
  echo "$1 | {\"message\":\"$2\"}" >>"$work/log"
}

# A run with $2 clock steps of $3 ms and waits of $4 ms has the result $1 (fast or slow) and the output $5.
expect_step() {
  : >"$work/log"
  log world-1 "The world stopped after $2 clock steps with an average of $3 ms."
  result=fast
  output=$(./check-clock-step.sh "$work/log" "$4") || result=slow
  [ "$result" = "$1" ] || fail "$2 clock steps of $3 ms with waits of $4 ms are $result, and not $1."
  [ "$output" = "$5" ] || fail "The output is: $output"
}

expect_step fast 101 3.40 10 \
  "One clock step needs 3.30 ms, and 0.10 ms more to wait for a processor. The limit is 15.10 ms."
expect_step slow 101 22.90 10 \
  "One clock step needs 22.80 ms, and 0.10 ms more to wait for a processor. The limit is 15.10 ms."
# The same code on a busy computer.
expect_step fast 101 26.80 800 \
  "One clock step needs 18.80 ms, and 8.00 ms more to wait for a processor. The limit is 23.00 ms."
expect_step slow 101 32.00 300 \
  "One clock step needs 29.00 ms, and 3.00 ms more to wait for a processor. The limit is 18.00 ms."
# Very long waits do not hide slow code.
expect_step slow 101 200.00 9250 \
  "One clock step needs 107.50 ms, and 92.50 ms more to wait for a processor. The limit is 25.00 ms."
# Without the numbers of Linux, the full time counts.
expect_step fast 101 14.90 unknown \
  "One clock step needs 14.90 ms, with an unknown time to wait for a processor. The limit is 15.00 ms."
expect_step slow 101 15.10 unknown \
  "One clock step needs 15.10 ms, with an unknown time to wait for a processor. The limit is 15.00 ms."
# A log without the time is an error.
: >"$work/log"
! ./check-clock-step.sh "$work/log" 0 >"$work/output" || fail "A log without clock steps is good."
grep -qx "The log does not have the time of the clock steps." "$work/output" ||
  fail "The output does not say that the time is missing."

start() {
  : >"$work/log"
  ./processor-waits.sh "$work/$1" "$work/log" >"$work/waits" &
  watcher=$!
}
# The control group is a pipe here. So the test continues only when the script reads the number, and the speed of
# the computer has no effect. The programs waited for $1 microseconds until now.
give_waits() {
  printf 'some avg10=9.00 avg60=9.00 avg300=9.00 total=%s\nfull avg10=0.00 avg60=0.00 avg300=0.00 total=7\n' \
    "$1" >"$work/numbers"
  timeout 30 sh -c 'cat "$0/numbers" >"$0/group/cpu.pressure"' "$work" || fail "The script does not read the waits."
}
# Waits for the end of the script, and compares its output with $1.
expect_waits() {
  timeout 30 tail --pid="$watcher" -f /dev/null || fail "$2: The script does not end."
  wait "$watcher" || fail "$2: The script failed."
  watcher=
  [ "$(cat "$work/waits")" = "$1" ] || fail "$2: The output is $(cat "$work/waits"), and not $1."
}
mkdir "$work/group"
mkfifo "$work/group/cpu.pressure"

# Only the time between the first plan and the end of the run counts.
start group
log scheduler-1 "Plan 1 has 7 steps. The reason: First plan"
give_waits 6000000
log scheduler-1 "Plan 2 has 5 steps. The reason: The part B2 arrived"
log scheduler-1 "The run is done at 56.5 seconds."
give_waits 7500000
expect_waits 1500 "A complete run"

start none
log scheduler-1 "Plan 1 has 7 steps. The reason: First plan"
log scheduler-1 "The run is done at 56.5 seconds."
expect_waits unknown "A computer without the numbers"

start group
log scheduler-1 "The run is done at 56.5 seconds."
give_waits 7500000
expect_waits unknown "A log without the first plan"

# The check removes the log of a failed run, which has no last line.
start none
log scheduler-1 "Plan 1 has 7 steps. The reason: First plan"
rm "$work/log"
expect_waits "" "A failed run"
