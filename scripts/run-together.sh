#!/bin/sh
# Does commands at the same time. The first argument is the largest number of commands that are active
# together, and each other argument is one command:
#   scripts/run-together.sh 2 "scripts/check-python.sh" "scripts/check-typescript.sh"
#
# The output of a command comes when the command ends, so the outputs are not mixed. A failed command
# does not stop the other ones. The exit code is 0 only when all commands are good. Ctrl+C stops all
# commands, and waits until they are away.
set -eu
limit=$1
shift

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
mkfifo "$work/ended"
exec 3<>"$work/ended"

# The process groups of the active commands. Each one also has the programs that the command starts.
groups=

stop() {
  trap '' INT TERM HUP PIPE
  # The terminal can be away already, and the commands must stop also then.
  echo "Stopping all commands ..." >&2 || true
  for group in $groups; do
    # At its very start, a command does not have its own group yet.
    kill -s TERM -- "-$group" 2>/dev/null || kill -s TERM "$group" 2>/dev/null || true
  done
  for group in $groups; do
    wait "$group" || true
    while kill -s 0 -- "-$group" 2>/dev/null; do sleep 0.1; done
  done
  exit 130
}
trap stop INT TERM HUP

# Starts the command $2 with the number $1.
start() {
  printf '%s' "$2" >"$work/$1.command"
  date +%s >"$work/$1.start"
  # shellcheck disable=SC2016 # The new shell reads the variables.
  setsid sh -c '
    code=0
    sh -c "$(cat "$0.command")" >"$0.output" 2>&1 </dev/null 3>&- || code=$?
    echo "${0##*/} $code" >&3
  ' "$work/$1" &
  echo $! >"$work/$1.group"
  groups="$groups $!"
}

# Shows the output and the result of the command with the number $1 and the exit code $2.
show() {
  command=$(cat "$work/$1.command")
  seconds=$(($(date +%s) - $(cat "$work/$1.start")))
  cat "$work/$1.output"
  if [ "$2" -eq 0 ]; then
    echo "Passed after $seconds s: $command"
  else
    echo "Failed with the code $2 after $seconds s: $command"
    echo "Failed: $command" >>"$work/failed"
  fi
}

# Takes the command with the number $1 out of the active groups. A later program can get its number.
forget() {
  ended=$(cat "$work/$1.group")
  wait "$ended" || true
  left=
  for group in $groups; do
    [ "$group" = "$ended" ] || left="$left $group"
  done
  groups=$left
}

started=0
active=0
while [ $# -gt 0 ] || [ "$active" -gt 0 ]; do
  if [ $# -gt 0 ] && [ "$active" -lt "$limit" ]; then
    started=$((started + 1))
    active=$((active + 1))
    start "$started" "$1"
    shift
  else
    read -r number code <&3
    active=$((active - 1))
    forget "$number"
    show "$number" "$code"
  fi
done

if [ -e "$work/failed" ]; then
  cat "$work/failed"
  exit 1
fi
echo "All $started commands passed."
