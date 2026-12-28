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

# The scheduler must also operate with real devices, so only its start program and the simulated clock
# can know that there is a simulation.
found=0
git grep --untracked -n -i -E 'simulat|gazebo|world|\b3d\b' -- \
  'scheduler/src/Estafet.Scheduler.Core/*.cs*' 'scheduler/src/Estafet.Scheduler.Plugins*.cs*' \
  'scheduler/src/Estafet.Scheduler.GrpcConnections/*.cs*' \
  'scheduler/src/Estafet.Scheduler.RestConnections/*.cs*' \
  'scheduler/src/Estafet.Scheduler.TcpConnections/*.cs*' >&2 || found=$?
case "$found" in
  0) fail "The core and the plugins of the scheduler must not know the simulation (see the lines above)" ;;
  1) ;; # There is no such line.
  *) fail "git cannot search the files of the scheduler" ;;
esac

for file in start.sh scripts/*.sh; do
  sh -n "$file" || fail "$file has a syntax error"
  [ -x "$file" ] || fail "$file is not executable"
done

exit "$status"
