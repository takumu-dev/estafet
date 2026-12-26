#!/bin/sh
# Checks that commit subjects follow Conventional Commits.
#   scripts/check-commits.sh                       the commits after origin/develop
#   scripts/check-commits.sh HEAD~1..HEAD          the commits of a range
#   scripts/check-commits.sh --subject "fix: ..."  one subject, for example of a pull request
set -eu

types='build|chore|ci|docs|feat|fix|perf|refactor|revert|style|test'

if [ "${1:-}" = --subject ]; then
  subjects=$2
else
  # GitHub and git write the subjects of merge commits.
  subjects=$(git log --no-merges --format=%s "${1:-origin/develop..HEAD}")
fi
[ -n "$subjects" ] || exit 0

wrong=$(printf '%s\n' "$subjects" | grep -Ev "^($types)(\([a-z0-9._/-]+\))?!?: [^ ]" || true)
if [ -n "$wrong" ]; then
  echo "These subjects do not have the form 'type(scope): summary':" >&2
  printf '%s\n' "$wrong" >&2
  echo "Types: $types" >&2
  exit 1
fi
