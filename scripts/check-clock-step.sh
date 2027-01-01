#!/bin/sh
# Checks the average time of a clock step in a fast run, and writes it with its limit.
#   scripts/check-clock-step.sh run.log 850
# The second argument is the output of scripts/processor-waits.sh for this run: how long its programs waited for
# a free processor, in milliseconds, or "unknown".
set -eu
log=$1
waits_ms=$2

# With this average, a run of 65 minutes (7,800 clock steps) needs less than 2 minutes on a computer without other
# work. Other programs on the computer make a clock step longer in two ways, and no slow code is the reason.
# First, the programs of the run wait for a free processor. Linux measures these waits, and they do not count.
# Second, a busy processor is slower, because the programs share its heat and its parts. Linux does not measure
# this, but it happens together with the waits, so the time of the waits also makes the limit higher.
limit_ms=15
# Slow code that calculates also waits longer on a busy computer. Without a maximum, long waits could hide it.
# On a laptop with 14 processors and 14 other programs that always calculate, normal code needed at most 19.1 ms
# without the waits, and code with 20 ms more work in each clock step needed at least 28.8 ms.
maximum_limit_ms=25

# The first clock step is not in the average of the world program.
sed -n 's/.*The world stopped after \([0-9]*\) clock steps with an average of \([0-9.]*\) ms.*/\1 \2/p' "$log" |
  awk -v waits_ms="$waits_ms" -v limit_ms="$limit_ms" -v maximum_limit_ms="$maximum_limit_ms" '
    $1 > 1 {
      wait_ms = waits_ms / ($1 - 1)
      step_ms = $2 - wait_ms
      limit_ms += wait_ms
      if (limit_ms > maximum_limit_ms) limit_ms = maximum_limit_ms
      waits = waits_ms ~ /^[0-9]+$/ ? sprintf("and %.2f ms more", wait_ms) : "with an unknown time"
      printf "One clock step needs %.2f ms, %s to wait for a processor. The limit is %.2f ms.\n", step_ms, waits, limit_ms
      measured = 1
      fast = step_ms <= limit_ms
    }
    END {
      if (!measured) print "The log does not have the time of the clock steps."
      exit !fast
    }'
