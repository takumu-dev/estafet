#!/bin/sh
# Tests the speed limit of scripts/check-run.sh with the images that have the tag $1. During a run, the world
# program stands still for most of the time, as if its code were much slower. The check must then fail, also
# when other programs use the processors.
set -eu
cd "$(dirname "$0")/.."
images=$1
scenario=one-part
name=slow-run
world=estafet-$images-$name-world-1

output=$(mktemp)
slowing=
clean_up() {
  [ -z "$slowing" ] || kill "$slowing" 2>/dev/null || true
  rm -f "$output"
}
trap clean_up EXIT
trap 'exit 130' INT TERM

fail() {
  cat "$output" >&2
  echo "check-slow-run: $1" >&2
  exit 1
}

# A stopped program does not wait for a processor, so Linux does not count this time as a wait. The program
# is the only child of the first process in the container.
make_slow() {
  # shellcheck disable=SC2016 # The shell in the container reads the variables.
  docker exec "$world" sh -c '
    until [ -e /tmp/ready ]; do sleep 0.1; done
    read -r program _ </proc/1/task/1/children
    while kill -s STOP "$program"; do
      sleep 0.2
      kill -s CONT "$program"
      sleep 0.01
    done' >/dev/null 2>&1
}
# The check repeats a slow run, and each run has its own container.
while :; do make_slow || sleep 0.1; done &
slowing=$!

result=0
scripts/check-run.sh "$scenario" "$images" standard "$name" >"$output" 2>&1 || result=$?
[ "$result" -eq 1 ] || fail "The check of a slow run ended with the code $result, and not with the code 1."
reason="check-run: $scenario: The clock steps are too slow\. One clock step needs [0-9.]* ms, .* The limit is [0-9.]* ms\."
grep -q "$reason" "$output" || fail "The check did not give this reason: $reason"
echo "slow-run: The check found the slow run. $(grep -o "One clock step needs.*" "$output" | tail -n 1)"
