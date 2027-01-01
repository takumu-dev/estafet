#!/bin/sh
# Checks the rules that belong to no single language.
set -eu
cd "$(dirname "$0")/.."

status=0
fail() {
  echo "check-repository: $1" >&2
  status=1
}

if ! grep -Eqx '(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)' VERSION || [ "$(wc -l <VERSION)" -ne 1 ]; then
  fail "VERSION must have one line with the form X.Y.Z"
fi

# The version is only in the VERSION file.
for file in $(git ls-files --cached --others --exclude-standard '*package.json' '*pyproject.toml' '*.csproj' '*.props'); do
  case "$file" in
    *package.json) pattern='^  "version"' ;;
    *pyproject.toml) pattern='^version = ' ;;
    # Directory.Build.props reads the VERSION file with $(...).
    *) pattern='<(Version|VersionPrefix)>[^$]' ;;
  esac
  if grep -Eq "$pattern" "$file"; then
    fail "$file has its own version. Use the VERSION file."
  fi
done

# Fails with a message when git grep finds a line. The other arguments go to git grep.
forbid() {
  message=$1
  shift
  found=0
  git grep --untracked -n "$@" >&2 || found=$?
  case "$found" in
    0) fail "$message (see the lines above)" ;;
    1) ;; # There is no such line.
    *) fail "git cannot search the files of the scheduler" ;;
  esac
}

# The scheduler must also operate with real devices, so only its start program and the simulated clock
# can know that there is a simulation.
forbid "The core and the plugins of the scheduler must not know the simulation" \
  -i -E 'simulat|gazebo|world|\b3d\b' -- \
  'scheduler/src/Estafet.Scheduler.Core/*.cs*' 'scheduler/src/Estafet.Scheduler.Plugins*.cs*' \
  'scheduler/src/Estafet.Scheduler.*Connections/*.cs*'

# The scheduler must also operate a different factory, so only the plugins of the machines can know
# what a machine does. A new type of machine adds its words here.
forbid_in_general_code() {
  forbid "The general code of the scheduler must not know a type of machine or what it does" "$@" -- \
    'scheduler/src/Estafet.Scheduler.Core/*.cs*' 'scheduler/src/Estafet.Scheduler.Plugins/*.cs*' \
    'scheduler/src/Estafet.Scheduler.Plugins.Testing/*.cs*' \
    'scheduler/src/Estafet.Scheduler.*Connections/*.cs*'
}
forbid_in_general_code -i -E 'cnc|machin(ed|ing)|wash|inspect'
# These words are also parts of general words, such as "execute", "consecutive" and "milliseconds". Thus
# they count only as full words, also in a name such as CutEnd or timeAfterCut.
end='(s|ed|ing|ting|ters?)?(\b|_|[[:upper:][:digit:]])'
forbid_in_general_code -E "(\\b|_)(cut|mill)$end|(Cut|Mill)$end|(\\b|_)(CUT|MILL)(\\b|_)"

for file in start.sh scripts/*.sh; do
  sh -n "$file" || fail "$file has a syntax error"
  [ -x "$file" ] || fail "$file is not executable"
done
scripts/test-run-together.sh || fail "scripts/run-together.sh has an error"
scripts/test-clock-step.sh || fail "The check of the clock steps has an error"

exit "$status"
