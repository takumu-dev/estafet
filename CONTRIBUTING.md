# How to contribute

Read the [code rules](docs/coding-conventions.md) before you write code. For a
large change, open an issue first, so that we can agree on the design.

## Tools

- .NET SDK 10
- [uv](https://docs.astral.sh/uv/). It installs Python 3.14, clang-format and
  clang-tidy.
- CMake 3.31 or newer, Ninja, and GCC 15 or newer
- Node.js 24 and [pnpm](https://pnpm.io)
- Docker with Docker Compose, only to start the factory

## Checks

Run all checks before you open a pull request:

```sh
scripts/check-all.sh
```

There is also one script for each language, for example
`scripts/check-python.sh`. The automatic checks run the same scripts for each
pull request.

## Work on one program

- **Web page:** start a run, and then run `pnpm --filter @estafet/web run dev`.
  The page then shows each change of the code immediately.
- **GraphQL API:** the C# code makes the schema. After a change, run the tests
  of the scheduler with `UPDATE_SCHEMA=<path to api/scheduler/schema.graphql>`.
  This writes the file again.
- **Grip of an arm:** start the scenario `three-shapes` and wait until the run is
  done. This command then does 20 picks with each part:

  ```sh
  docker exec estafet-arm-2-1 /opt/estafet/bin/python -m estafet_arm_grpc.grip_test
  ```

## Branches

| Branch           | Use                               | Made from | Goes into            |
| ---------------- | --------------------------------- | --------- | -------------------- |
| `main`           | Released versions only, with tags |           |                      |
| `develop`        | The newest code, default branch   | `main`    |                      |
| `feature/<name>` | One change                        | `develop` | `develop`, squash    |
| `release/X.Y.Z`  | A [release](docs/releasing.md)    | `develop` | `main`, merge commit |
| `hotfix/X.Y.Z`   | An urgent correction of a release | `main`    | `main`, merge commit |

Do not push to `main` or `develop`. Each change goes through a pull request.

## Commits

Commit subjects and pull request titles follow
[Conventional Commits](https://www.conventionalcommits.org): `type(scope): summary`.

- The types are `build`, `chore`, `ci`, `docs`, `feat`, `fix`, `perf`,
  `refactor`, `revert`, `style` and `test`.
- A `!` before the colon marks a breaking change. See
  [versions](docs/versioning.md).
- The subject of the squash commit is the title of the pull request.

## License

Your contribution has the [Apache License 2.0](LICENSE), as all code in this
repository.
