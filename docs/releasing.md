# Releases

A release puts the code of `develop` on `main`, with a tag `vX.Y.Z`. The steps
use version 0.2.0 as an example.

1. Make sure that all checks on `develop` are green. Find the version with the
   [version rules](versioning.md).
2. Make the branch `release/0.2.0` from `develop`.
3. Write `0.2.0` into the file `VERSION`. Add the section `0.2.0` to
   `CHANGELOG.md`, with the breaking changes first. Say what a user must do for
   each of them.
4. Commit with the subject `chore(release): 0.2.0`. Open a pull request into
   `main`. Merge it with a merge commit, not with a squash.
5. Tag the merge commit on `main` with `v0.2.0` and push the tag.
6. Make a GitHub release from the tag. Its text is the section of
   `CHANGELOG.md`.
7. Merge `main` back into `develop` with a pull request and a merge commit.
   Its title is `chore: merge 0.2.0 into develop`. Thus `develop` contains the
   tag.

An urgent correction of a release goes on a branch `hotfix/0.2.1` from `main`.
Do the steps 3 to 7 with that branch.
