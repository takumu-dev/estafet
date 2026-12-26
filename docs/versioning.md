# Versions

Estafet uses [semantic versions](https://semver.org) with the form `X.Y.Z`.

## One version

The full repository has one version. All programs are released together, because
they use the same API definitions and people start them together. A version for
each program would only add combinations that nobody tests.

The version is in the file [`VERSION`](../VERSION) and in no other place. Each
program gets it from there, and can show it at run time:

| Language   | How to read the version                 |
| ---------- | --------------------------------------- |
| C#         | `Estafet.Common.ProductVersion.Current` |
| Python     | `estafet_common.product_version()`      |
| C++        | `estafet::product_version()`            |
| TypeScript | `productVersion` from `@estafet/common` |

Before the first release, the version is `0.0.0`. The first release is `v0.1.0`.

## What each number means

| Change                           | Before 1.0 | From 1.0 |
| -------------------------------- | ---------- | -------- |
| Breaking change                  | `Y`        | `X`      |
| New function that breaks nothing | `Y`        | `Y`      |
| Correction that breaks nothing   | `Z`        | `Z`      |

A breaking change is a change that can stop something that a user made or uses:

- the API definitions in [`api/`](../api/README.md)
- the formats of the files that users write
- the commands that users type, and their options
- saved data that a new version cannot read

A change inside a program is not a breaking change.

Version 1.0.0 comes when these interfaces stay the same in real use.

## How to mark a change

The commit subject shows the type of a change, see
[commits](../CONTRIBUTING.md#commits). A breaking change has a `!` before the
colon, for example `feat(api)!: rename the order state`. Its text says what the
user must do.
