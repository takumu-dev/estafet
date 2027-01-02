# Code rules

A tool checks each rule when this is possible. The configuration files are then
the exact rule, and this document only gives the reason. The other rules are
here in full.

## All languages

- **Warnings stop the build.** The format check, the static analysis and the
  type check are strict from the first line of code. It is much more work to
  turn them on later.
- **Suppress one finding, not a rule.** A suppression names the rule and gives
  the reason on the same line. If a rule is wrong for the full repository, turn
  it off in the configuration file, with the reason beside it.
- **Expected failures are values.** A failure that correct code can meet (a
  device is busy, a connection stops, a file is not valid) is part of the result
  of a function. Exceptions are for errors in the code and for libraries that
  throw them. Catch an exception of a library where the library is called.
- **Check data at the border.** Data from a network or a file has no known type
  until the program checks it. After the check, the code uses exact types.
- **Units are in the name** when the type does not show them: `width_mm`,
  `timeoutSeconds`.
- **Time comes from a clock that the caller gives.** Do not read the computer
  clock or sleep in the logic. Thus tests are fast and always give the same
  result.
- **No hidden global state.** Give each object what it needs when you make it.
- **Comments say why, not what.** Write comments and documents in simple
  English: short sentences, active voice, one meaning for each word. Names in
  code use American spelling.
- **Few dependencies.** Before you add one, check its license, its maintenance
  and its real source. Permitted licenses: Apache 2.0, MIT, BSD, ISC, Zlib,
  BSL 1.0 and similar ones. Each version is fixed in a lock file or with a hash.
  There is one exception: the CNC program uses `asyncua` with the LGPL 3, because
  no other free library makes an OPC UA server in Python. The program uses it as a
  separate package and does not change it. A published image with this package must
  also contain the text of its license. A tool that only the checks use, and that is
  in no image of a program, can have a different license, as the compiler `gcc` and
  its cache `ccache` have.

## Design

The five SOLID principles apply to all code:

- **One reason to change.** A module or class has one task. For example, the
  planner makes plans, and it does not send orders.
- **Open for new parts, closed for changes.** A new vendor is a new
  plugin of the scheduler. It does not change the planner, the executor or the
  other plugins.
- **Each implementation keeps the promise of its interface.** Code that uses an
  interface operates with each implementation of it, also with the one of a
  test. It does not ask which one it has.
- **Small interfaces.** A caller sees only what it uses. For example, an arm can
  move a part, a machine can process a part, and a fleet manager can bring a
  vehicle, but there is no interface with all of them.
- **Logic does not depend on technology.** The logic owns its interfaces, and
  the code for a network, a file or a simulator implements them.

Do not add an interface or a layer before two implementations need it. The one
of a test counts.

## Practices

- **Ports and adapters.** The logic of a program does not know the protocol or
  the simulator. An adapter translates between the two, and only the start of
  the program selects the adapter.
- **Device plugins.** The adapters of the scheduler for the devices are plugins,
  and each one is a separate project. One plugin supports the devices of one
  vendor, because one company knows all of them and tests them together. The only
  exception is a plugin for a full standard that many vendors obey. The kinds of
  devices have separate lists of products, so the scheduler refuses an arm in the
  place of a machine. If two products have different APIs, the plugin has one
  adapter for each API, and the product selects it. The plugins of this repository are
  built together with the scheduler. All others come from the folder `plugins/`, each one
  with its own copies of its libraries. A plugin uses only the interface project
  `Estafet.Scheduler.Plugins`, and for gRPC, REST or plain TCP also the common
  rules for connections in `Estafet.Scheduler.GrpcConnections`,
  `Estafet.Scheduler.RestConnections` or `Estafet.Scheduler.TcpConnections`. The
  core uses no plugin. Only the plugin reads the address and the settings of its
  device. A plugin does not know if the device is real or simulated.
- **Simulated or real.** The scheduler gets its clock from a setting, and only the
  start program knows the list of clocks. The core and the plugins contain no code
  and no word about a simulation, and `scripts/check-repository.sh` checks this.
- **General scheduler.** The core, the plugin interface and the common code for
  plugins have no word for a type of machine or for what it does, also not in a
  comment or an error text. A type of machine is only a name in the factory file and
  the products file, and the result of a step is only good or not good. A rule that
  only one factory needs comes from these files or from a plugin. The reason is that
  the same scheduler must operate a different factory, or a laboratory, without a
  change of its code. `scripts/check-repository.sh` checks the words, and a test
  completes a run with invented types of machines. The words of a new type of
  machine go into the list of this check.
- **Contract tests.** A test compares each program with the definition of its
  API in `api/`, and with the common rules for devices. Both sides of an API have
  such a test. The common rules for plugins are in
  `Estafet.Scheduler.Plugins.Testing`, and each plugin has a test class that
  inherits them.
- **Explicit states.** An order, a step and a run have a fixed list of states and
  permitted changes. The code refuses all other changes.
- **Safe repeats.** Each order has a number. The same order with the same number
  is safe to send again, because a device does it only one time. Each request
  over a network has a time limit and a rule for a repeat.
- **Traceable runs.** Each program writes one JSON object for each log line, with
  the time, the level, the program and the run. A line about a part or an order
  also has its name or number.
- **Rules with random data.** The rules of a planner have tests with many random
  cases. The seed is constant, so that a failure comes again. The check of the
  rules does not use the code of the planner.
- **Repeatable runs.** Each run saves its factory file, its products file, its
  scenario, its random seed and the version of the programs. The same data gives the same run.
- **Full factory without 3D.** Before each merge, `scripts/check-runs.sh` does
  each scenario with all programs, as fast as possible and without the 3D world.
- **Work holds the clock.** A program that starts work for a time of the run takes
  a hold of its clock, and releases it when the work ends or waits for a later
  time. Take the hold before the first wait of the function, so that nobody sees an
  idle program between two steps. The clock of a fast run waits for all holds. All
  other clocks ignore them, so the code does not know which clock it has.
- **Speed limits are tests.** A check fails if a clock step of a fast run needs
  more than 15 ms on average in two runs. Other work on the computer must not look like
  slow code. So the time in which the programs of the run waited for a free processor does
  not count, and it also makes the limit higher, to at most 25 ms, because a busy
  processor is slower. `scripts/check-slow-run.sh` makes a program slow, and the check must
  then fail. A test fails if the first plan for 12 or 24 parts needs more than 20 seconds,
  or if a new plan during a run with 12 parts needs more than 2 seconds. Before a release,
  `scripts/check-3d-run.sh` does the full run in 3D. It fails if the average speed of the
  3D world is less than 0.95 of real time, or if the run needs over 10% more time than its
  first plan.
- **Clean start and stop.** Each program reports when it is ready, and it waits
  for the programs that it needs. When it stops, it starts no new order and lets
  the active one end. An order that takes too long is failed, so that no order
  stays open.

## Tests

- Write the test first, and see it fail.
- Test through the public interface of a module, so that a change inside the
  module does not break the test.
- The name of a test is a sentence that says what holds.
- A test does not depend on other tests, on the network or on the speed of the
  computer.
- A corrected error gets a test that fails without the correction.

## C#

| Subject  | Rule                                                         |
| -------- | ------------------------------------------------------------ |
| Version  | .NET 10, C# 14                                               |
| Format   | `dotnet format` with `.editorconfig`                         |
| Analysis | All .NET analyzers (`latest-all`), nullable types on         |
| Packages | Versions only in `Directory.Packages.props`, with lock files |
| Tests    | xUnit                                                        |

- Types that hold data are `record` types that do not change.
- A class is `sealed`, unless it is made for inheritance.
- Give a `CancellationToken` to each asynchronous function that waits. Do not
  use `.Result` or `.Wait()`.
- Do not hide a null warning with `!`, unless the line shows why it is safe.

## Python

| Subject  | Rule                                       |
| -------- | ------------------------------------------ |
| Version  | Python 3.14                                |
| Format   | `ruff format`, 100 characters              |
| Analysis | All rules of Ruff, and mypy in strict mode |
| Packages | One uv workspace, with `uv.lock`           |
| Tests    | pytest, and each warning is an error       |

- Each function has types. Use `Any` only where a library gives no types.
- Types that hold data are frozen data classes.
- Use `asyncio` for programs that wait for more than one connection.

## C++

| Subject  | Rule                                                                |
| -------- | ------------------------------------------------------------------- |
| Version  | C++23 without compiler extensions                                   |
| Format   | clang-format, 100 characters                                        |
| Analysis | clang-tidy with the large rule groups, and strict compiler warnings |
| Build    | CMake presets, and the address and undefined behavior sanitizers    |
| Tools    | A Docker image with the compiler, ROS 2, Gazebo and the libraries   |
| Tests    | Catch2                                                              |

- Types are `PascalCase`. Functions, variables and constants are `snake_case`.
  Private members end with an underscore.
- A function that can fail returns `[[nodiscard]] std::expected<T, E>`.
- Use values first, and `std::unique_ptr` for one owner. A plain pointer never
  owns. Do not write `new` or `delete`.
- Each target uses `estafet_target_conventions` from `cmake/`.

## TypeScript

| Subject  | Rule                                                   |
| -------- | ------------------------------------------------------ |
| Version  | Node.js 24 and TypeScript 6                            |
| Format   | Prettier, 100 characters                               |
| Analysis | typescript-eslint with the strict rules that use types |
| Packages | One pnpm workspace, with `pnpm-lock.yaml`              |
| Tests    | Vitest                                                 |

- Do not use `any`, and do not use `as` to change a type without a check.
- States that exclude each other are one union type with a `kind` field, not
  many optional fields.
- Use named exports only.
- TypeScript 6 stays until typescript-eslint can read the code of TypeScript 7.

## Where code goes

- The program of a device goes into `devices/`, in a folder with a name from the vendor and the
  model, for example `devices/frasmark-m5/`. Its image, package and module have the same name. The
  type, the API and the language are in the table in the [README](../README.md#device-programs).
- Each other program has its own folder at the top level.
- Code that two or more programs in one language use goes into `common/`, in the
  folder of the language. Do not put code there before a second program needs it.
- API definitions go into [`api/`](../api/README.md).
