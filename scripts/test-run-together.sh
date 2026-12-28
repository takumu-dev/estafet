#!/bin/sh
# Tests scripts/run-together.sh.
set -eu
cd "$(dirname "$0")"

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

fail() {
  echo "test-run-together: $1" >&2
  cat "$work/output" >&2
  exit 1
}

# The commands write at the same time, and each output stays together.
./run-together.sh 2 \
  'for line in 1 2 3; do echo "a $line"; sleep 0.1; done' \
  'for line in 1 2 3; do echo "b $line" >&2; sleep 0.1; done' >"$work/output" 2>&1 ||
  fail "Two good commands gave an error."
[ "$(grep '^[ab] ' "$work/output" | cut -c 1 | uniq | wc -l)" -eq 2 ] ||
  fail "The outputs of two commands are mixed."

# The commands are active at the same time: each one waits for the other one.
meet='touch "$0/$1"; for try in $(seq 100); do [ ! -e "$0/$2" ] || exit 0; sleep 0.1; done; exit 1'
./run-together.sh 2 "sh -c '$meet' '$work' one two" "sh -c '$meet' '$work' two one" \
  >"$work/output" 2>&1 || fail "Two commands were not active at the same time."

# One failed command is an error, and the other ones continue to their end.
code=0
./run-together.sh 2 'echo reason; exit 3' 'sleep 0.3; echo other' >"$work/output" 2>&1 || code=$?
[ "$code" -eq 1 ] || fail "A failed command gave the code $code, and not 1."
grep -qx "Failed with the code 3 after [0-9]* s: echo reason; exit 3" "$work/output" ||
  fail "The output does not say which command failed."
grep -qx reason "$work/output" || fail "The messages of the failed command are not there."
grep -qx other "$work/output" || fail "A failed command stopped a different one."
[ "$(tail -n 1 "$work/output")" = "Failed: echo reason; exit 3" ] ||
  fail "The last line does not name the failed command."

# No more commands than the limit are active.
active='mkdir "$0/active" || exit 1; sleep 0.1; rmdir "$0/active"'
./run-together.sh 1 "sh -c '$active' '$work'" "sh -c '$active' '$work'" >"$work/output" 2>&1 ||
  fail "More commands than the limit were active."

# A stop also stops the programs that the commands started, and waits until they are away. This is also
# necessary when the terminal is away and nobody can write there, as with /dev/full.
for stop in "INT $work/output" "TERM $work/output" "HUP $work/output" "HUP /dev/full"; do
  signal=${stop%% *}
  rm -f "$work/clean" "$work/ready"
  # A script starts its background programs with Ctrl+C ignored, and env changes this back.
  env --default-signal=INT ./run-together.sh 2 \
    "sh -c 'trap \"sleep 0.3; touch $work/clean; exit\" TERM; touch $work/ready; while :; do sleep 0.05; done'; :" \
    'sleep 1000' 'sleep 1000' >"${stop#* }" 2>&1 &
  runner=$!
  for _ in $(seq 100); do [ ! -e "$work/ready" ] || break; sleep 0.1; done
  kill -s "$signal" "$runner"
  code=0
  wait "$runner" || code=$?
  [ "$code" -eq 130 ] || fail "A stop with $signal gave the code $code, and not 130."
  [ -e "$work/clean" ] || fail "The stop with $stop did not wait for a command."
done
