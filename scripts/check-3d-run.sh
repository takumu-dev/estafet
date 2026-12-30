#!/bin/sh
# Does one scenario with all programs in 3D, at the speed of the real factory. Writes the comparison of the
# plan, the actual run and the simple rule for the release notes, and checks the limits of a release.
#   scripts/check-3d-run.sh full-run            builds the images first
#   scripts/check-3d-run.sh full-run check-1    with the images that have the tag "check-1"
# The scenario full-run needs approximately one hour. Do no other work on the computer during that time.
set -eu
cd "$(dirname "$0")/.."
scenario=$1
images=${2:-}

fail() {
  echo "check-3d-run: $1" >&2
  exit 1
}

log=$(mktemp)
trap 'rm -f "$log"' EXIT
# The shell waits for the start command, which removes the containers of the run.
trap 'exit 130' INT TERM

echo "The run starts. Its web page is http://localhost:8080, and its log is $log"
result=0
./start.sh "$scenario" --stop-at-end ${images:+--images "$images"} >"$log" 2>&1 || result=$?
folder=$(sed -n 's/^The run is in //p' "$log")
if [ -z "$folder" ]; then
  cat "$log" >&2
  fail "$scenario did not start"
fi
# The containers are away, so the speed of the 3D world is only in this log. A failed run also keeps it.
mv "$log" "$folder/start.log"
if [ "$result" -ne 0 ]; then
  tail -n 50 "$folder/start.log" >&2
  fail "$scenario ended with the code $result. Its files are in $folder"
fi

docker run --rm --user "$(id -u):$(id -g)" --network none --volume "$folder:/run-folder:ro" \
  --entrypoint /opt/estafet/bin/python "estafet-launcher:${images:-local}" \
  -m estafet_launcher.report /run-folder >"$folder/report.md" || result=$?
cat "$folder/report.md"
[ "$result" -eq 0 ] || fail "The run is not good enough for a release, or it has no report. Its files are in $folder"
echo "The run is good enough for a release. The report is in $folder/report.md"
