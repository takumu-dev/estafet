#!/bin/sh
# Makes a machine slow during a fast run, in the same way as the web page does it. The run must continue
# to its end, and the scheduler must notice that a step is late.
#   scripts/check-problem.sh check-1          with the images that have the tag "check-1"
#   scripts/check-problem.sh check-1 other    the same with the factory file factories/other.yaml
set -eu
cd "$(dirname "$0")/.."
images=$1
factory=${2:-}
name=$images-problem

work=$(mktemp -d)
log=$work/log
run=
clean_up() {
  # The start command removes the containers of the run.
  [ -z "$run" ] || { kill -s TERM "$run" 2>/dev/null && wait "$run"; } || true
  rm -rf "$work" "runs/.lock-$name"
}
trap clean_up EXIT
trap 'exit 130' INT TERM

fail() {
  tail -n 50 "$log" >&2
  echo "check-problem: $1" >&2
  exit 1
}

# Repeats a command until it is successful. The programs need some time for their start.
repeat() {
  until "$@"; do
    kill -s 0 "$run" 2>/dev/null || fail "The run ended before this was successful: $*"
    sleep 0.05
  done
}

# Docker selects no port here, because the requests need the address before the end of the run.
port=$((20000 + $$ % 20000))
url=http://localhost:$port
./start.sh one-part ${factory:+--factory "$factory"} --fast --stop-at-end --port "$port" \
  --images "$images" --name "$name" >"$log" 2>&1 &
run=$!

ask() {
  curl --silent --output "$work/answer" --write-out '%{http_code}' "$url/problems" \
    --header 'Content-Type: application/json' --data '{"device": "inspection-1"}' "$@" || true
}
is_made() {
  [ "$(ask)" = 201 ]
}
# The world program is ready before the run starts, so the problem comes in the only inspection.
repeat is_made
code=$(ask --header 'Origin: http://example.com')
[ "$code" = 403 ] || fail "A different web site got the answer $code, and not 403."
repeat curl --silent --fail --output "$work/page" "$url/"
grep -q '<div id="root">' "$work/page" || fail "The web server does not give the page of the run."

result=0
wait "$run" || result=$?
run=
[ "$result" -eq 0 ] || fail "The run ended with the code $result, and not with the code 0."
late="The reason: The part checked-block-1 is late at inspection-1"
grep -q "$late" "$log" || fail "The log does not have: $late"
echo "problem: $(grep -o "The run is done at [0-9.]* seconds" "$log"), and the machine was slow."
