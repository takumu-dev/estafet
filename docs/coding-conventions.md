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

- Each program has its own folder at the top level.
- Code that two or more programs in one language use goes into `common/`, in the
  folder of the language. Do not put code there before a second program needs it.
- API definitions go into [`api/`](../api/README.md).
