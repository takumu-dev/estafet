#!/bin/sh
# Writes how long the programs of a run waited for a free processor while the clock of the run moved, in
# milliseconds of real time, or "unknown". Start it together with the run. It ends with the run, or when the
# log of the run is away.
#   scripts/processor-waits.sh /sys/fs/cgroup/some.slice run.log
# The first argument is the folder of the control group with all programs of the run. Linux counts there the
# time in which one or more of them were ready to work, but had no processor.
set -eu
group=$1
log=$2

first="Plan 1 has"
last="The run is done at"

has() {
  grep -q "\"message\":\"$1" "$log" 2>/dev/null
}
# Not each computer has these numbers, for example when Docker is in a virtual machine.
waited_us() {
  sed -n 's/^some .*total=//p' "$group/cpu.pressure" 2>/dev/null || true
}

# The clock stands still before the first plan, so the start of the programs does not count.
start_us=
until has "$last"; do
  [ -e "$log" ] || exit 0
  if [ -z "$start_us" ] && has "$first"; then start_us=$(waited_us); fi
  sleep 0.1
done
end_us=$(waited_us)
if [ -n "$start_us" ] && [ -n "$end_us" ]; then
  echo $(((end_us - start_us) / 1000))
else
  echo unknown
fi
