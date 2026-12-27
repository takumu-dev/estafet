# Estafet

Estafet is a simulated robot factory. Robots pass parts between machines, and
one scheduler plans the work to get the shortest total time. Each machine and
each robot has its own API, and the scheduler controls the factory only through
these APIs.

The project is at its start, and there is no release yet. Until now, one arm
takes parts to an inspection machine and back, and a second arm does the same
with a CNC machine. No part goes from one arm to the other yet.

## Start

You need Linux, a graphics processor and Docker with Docker Compose. The images
need about 10 GB, and the first start takes some minutes.

```sh
./start.sh
```

Then open <http://localhost:8080>. The page shows the plan, and when each step
starts and ends. Ctrl+C stops the run. An active movement of an arm ends first.

| Command                     | Effect                                  |
| --------------------------- | --------------------------------------- |
| `./start.sh machining`      | Uses a different file from `scenarios/` |
| `./start.sh --window`       | Also opens the 3D window of Gazebo      |
| `./start.sh --fast`         | Does the run without 3D, in seconds     |
| `./start.sh --stop-at-end`  | Stops when the run ends                 |
| `./start.sh --factory NAME` | Uses a different file from `factories/` |
| `./start.sh --help`         | Shows all options                       |

The options `--window` and `--fast` are not possible together, and also not
`--window` and `--stop-at-end`.

The file in `factories/` has the position of each object. If you change a
position, the object moves in the 3D world at the next start. For each arm and
each machine, the file also has the vendor, the model, the plugin of the
scheduler, the address and the parts that the device accepts. The vendors and the
models are not real. The start command checks the file, and explains each error in
one sentence.

Each run has a folder in `runs/`, with a SQLite file of its plan and its orders,
and with all data that is necessary to do the run again.

## Fast runs

A run in 3D needs approximately as long as in a real factory. With `--fast`, the
same programs do the same scenario without Gazebo and without a graphics
processor. A run of 65 minutes then needs some seconds.

The world program then only knows which part is in which place, and each movement
of an arm takes the planned time from the factory file. The clock moves in steps
of 0.5 seconds, so a movement or a process always ends at one of these steps. It
stands still until the scheduler and all devices confirm that their work for this
time is complete. Thus the result does not depend on the speed of the computer.

A scenario can also say what goes wrong, for 3D and for fast runs:

```yaml
problems:
  - { part: A1, step: 1, extra_seconds: 300 } # The machine needs 5 minutes more.
  - { part: B1, step: 1, inspection: rejected } # The part is not good.
```

The scheduler does not read these problems. It gets to know them only from the
devices, when they occur.

## Security

No program is open to other computers. Only the web page has a port, and only
this computer can connect to it.

## Programs

```mermaid
flowchart LR
  page[Web page] -- GraphQL --> scheduler[Scheduler]
  scheduler -- ROS 2 --> arm1[Arm 1]
  scheduler -- gRPC --> arm2[Arm 2]
  scheduler -- OPC UA --> cnc[CNC machine]
  scheduler -- REST --> inspection[Inspection machine]
  world[World program, with or without Gazebo] -- simulated clock --> scheduler
  arm1 -- world link --> world
  arm2 -- world link --> world
  cnc -- world link --> world
  inspection -- world link --> world
```

The world link is the hardware of the devices: it has the motors and the
sensors. The scheduler has no connection to it.

The scheduler also does not depend on the simulation. Its setting `Clock` selects
the time of a run:

| Value       | Time                                                             |
| ----------- | ---------------------------------------------------------------- |
| `simulated` | The clock of the world program. This is the standard value.      |
| `real`      | The clock of the computer. The scheduler needs no world program. |

This makes the scheduler ready for real devices, but nobody tested it with real
devices until now. See
[how to start it without the simulation](CONTRIBUTING.md#start-the-scheduler-without-the-simulation).

The scheduler knows no device API itself. A plugin translates the orders for one
type of device, and the factory file says which plugin each device uses. Thus a
new device API needs [a new plugin](CONTRIBUTING.md#support-a-new-device), and no
change of the planner or of the other plugins.

## Repository

| Folder        | Contents                                                                                                       |
| ------------- | -------------------------------------------------------------------------------------------------------------- |
| `api/`        | The [definitions of all APIs](api/README.md)                                                                   |
| `arm-grpc/`   | The program of an arm with a gRPC API, in Python                                                               |
| `arm-ros2/`   | The program of an arm with a ROS 2 action, in C++                                                              |
| `cnc-opcua/`  | The program of a CNC machine with an OPC UA API, in Python                                                     |
| `common/`     | Code that the programs of one language share                                                                   |
| `docs/`       | Rules for [code](docs/coding-conventions.md), [versions](docs/versioning.md) and [releases](docs/releasing.md) |
| `factories/`  | The factory files: all objects with their positions                                                            |
| `inspection/` | The program of an inspection machine with a REST API, in TypeScript                                            |
| `launcher/`   | Makes the 3D world and the list of programs from the factory file                                              |
| `scenarios/`  | The scenario files: the parts of a run and their steps                                                         |
| `scheduler/`  | The scheduler with its GraphQL API, in C#                                                                      |
| `scripts/`    | The checks                                                                                                     |
| `web/`        | The web page, in TypeScript with React                                                                         |
| `world/`      | The world program: it gives the clock and the world link, with Gazebo or with a simple calculation             |

[How to contribute](CONTRIBUTING.md) lists the tools and the steps for a change.
[Security](SECURITY.md) says how to report a security problem.

## License

Estafet has the [Apache License 2.0](LICENSE).
