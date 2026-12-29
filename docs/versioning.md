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

The only exception is the interface for the device plugins of the scheduler,
because a plugin can come from a different repository and can be older than the
scheduler. Its version is the `AssemblyVersion` of `Estafet.Scheduler.Plugins`.
The compiler writes this version into each plugin, so a plugin always says for
which version it was built. The version changes only when the interface changes,
with the same meaning of the numbers as below. The scheduler refuses a plugin whose
version does not fit. Before 1.0, the first two numbers must be the same. From 1.0, a
plugin can be for an older version with the same first number. The package of the interface
has the same version, and `plugin-kit/example/Directory.Packages.props` also names it. A correction that
changes nothing for a plugin changes only the third number.

The other packages of the [plugin development kit](plugin-guide.md) have the version of the product:
the standard tests, the connection libraries and the template. The scheduler never compares their
version, because a plugin brings its own copies and the tests stay with the person who wrote them.
With the version of the interface, a change of the tests would make each present plugin invalid.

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
- the folder for plugins
- the commands that users type, and their options
- the interface for the device plugins of the scheduler
- the other packages of the plugin development kit
- saved data that a new version cannot read

A change inside a program is not a breaking change.

Version 1.0.0 comes when these interfaces stay the same in real use.

## How to mark a change

The commit subject shows the type of a change, see
[commits](../CONTRIBUTING.md#commits). A breaking change has a `!` before the
colon, for example `feat(api)!: rename the order state`. Its text says what the
user must do.
