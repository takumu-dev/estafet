# Estafet

Estafet is a simulated robot factory. Robots pass parts between machines, and
one scheduler plans the work to get the shortest total time. Each machine and
each robot has its own API, and the scheduler controls the factory only through
these APIs.

The project is at its start, and there is no release yet.

## Repository

| Folder     | Contents                                                                                                       |
| ---------- | -------------------------------------------------------------------------------------------------------------- |
| `api/`     | The [definitions of all APIs](api/README.md)                                                                   |
| `common/`  | Code that the programs of one language share                                                                   |
| `docs/`    | Rules for [code](docs/coding-conventions.md), [versions](docs/versioning.md) and [releases](docs/releasing.md) |
| `scripts/` | The checks                                                                                                     |

[How to contribute](CONTRIBUTING.md) lists the tools and the steps for a change.
[Security](SECURITY.md) says how to report a security problem.

## License

Estafet has the [Apache License 2.0](LICENSE).
