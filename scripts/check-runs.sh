#!/bin/sh
# Does each scenario with all programs, as fast as possible and without the 3D world. This needs only
# Docker with Docker Compose.
set -eu
cd "$(dirname "$0")/.."

# With this average, a run of 65 minutes (7,800 clock steps) needs less than 2 minutes.
step_limit_ms=15

status=0
fail() {
  echo "check-runs: $1" >&2
  status=1
}

log=$(mktemp)
trap 'rm -f "$log"' EXIT

for file in scenarios/*.yaml; do
  scenario=$(basename "$file" .yaml)
  code=0
  expected="The run is done at [0-9.]* seconds"
  case $scenario in
    # The simple rule needs 75 minutes, and the start plan of the solver needs 71.
    full-run) expected="The run is done at 3[78][0-9][0-9]\.[0-9]* seconds" ;;
    # One step takes 300 seconds more than planned.
    late-part) expected="The run is done at [3-9][0-9][0-9]\.[0-9]* seconds" ;;
    rejected-part)
      code=1
      expected="The run failed. inspection-1: The part B1 is rejected"
      ;;
  esac
  result=0
  # Port 0 is a free port of the computer.
  ./start.sh "$scenario" --fast --stop-at-end --port 0 >"$log" 2>&1 || result=$?
  if [ "$result" -ne "$code" ] || ! grep -q "$expected" "$log"; then
    tail -n 50 "$log" >&2
    fail "$scenario ended with the code $result, and not with the code $code and: $expected"
    continue
  fi
  if grep -q "The planner made a plan with an error" "$log"; then
    fail "$scenario: $(grep "The planner made a plan with an error" "$log")"
  fi
  end=$(sed -n 's/.*"message":"\(The run .*\)"}.*/\1/p' "$log")
  step_ms=$(sed -n 's/.*clock steps with an average of \([0-9.]*\) ms.*/\1/p' "$log")
  echo "$scenario: $end One clock step needs $step_ms ms."
  awk -v step="${step_ms:-none}" -v limit="$step_limit_ms" \
    'BEGIN { exit !(step ~ /^[0-9.]+$/ && step + 0 <= limit) }' ||
    fail "$scenario: The average clock step needs ${step_ms:-an unknown number of} ms, and the limit is $step_limit_ms ms"
done

exit "$status"
