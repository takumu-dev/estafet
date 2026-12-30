#!/bin/sh
# Checks the edit mode of the start command with the images that have the tag $1: its options, its web page
# and its API. This changes no factory.
set -eu
cd "$(dirname "$0")/.."
images=$1

work=$(mktemp -d)
editor=
stop() {
  [ -z "$editor" ] || kill -s TERM "$editor" 2>/dev/null || true
  rm -rf "$work"
}
trap stop EXIT
trap 'exit 130' INT TERM

fail() {
  echo "check-editor: $1" >&2
  cat "$work/output" >&2
  exit 1
}

for options in one-part --fast --window --stop-at-end "--seed 2" "--name a" "--factory standard" "--speed 2"; do
  # shellcheck disable=SC2086 # Each word is an option.
  ! ./start.sh --edit --images "$images" $options >"$work/output" 2>&1 ||
    fail "The edit mode accepted $options."
  grep -qx "The factory editor has only the options --port and --images." "$work/output" ||
    fail "There is no clear reason for the refusal of $options."
done

# Docker selects no port here, because the page must know its own address.
port=$((20000 + $$ % 20000))
url=http://localhost:$port
./start.sh --edit --port "$port" --images "$images" >"$work/output" 2>&1 &
editor=$!
until grep -q "^The factory editor is ready: $url " "$work/output"; do
  kill -s 0 "$editor" 2>/dev/null || fail "The editor did not start."
  sleep 0.1
done

curl --silent --fail "$url/" >"$work/page" || fail "The editor has no page."
script=$(grep -o '/assets/[^"]*\.js' "$work/page") || fail "The page has no script."
curl --silent --fail --output /dev/null "$url$script" || fail "The editor does not give the script of the page."
ask() {
  curl --silent "$url/graphql" --header 'Content-Type: application/json' "$@" \
    --data '{"query": "{ factory(name: \"standard\") { isReadOnly problems } }"}'
}
[ "$(ask)" = '{"data": {"factory": {"isReadOnly": true, "problems": []}}}' ] ||
  fail "The editor cannot read the standard factory: $(ask)"
[ "$(ask --header 'Origin: http://example.com')" = "The request comes from a different web site." ] ||
  fail "The editor answered a different web site."

kill -s TERM "$editor"
code=0
wait "$editor" || code=$?
editor=
[ "$code" -eq 0 ] || fail "The editor ended with the code $code."
echo "The edit mode is correct."
