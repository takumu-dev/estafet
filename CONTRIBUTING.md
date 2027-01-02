# How to contribute

Read the [code rules](docs/coding-conventions.md) before you write code. For a
large change, open an issue first, so that we can agree on the design.

## Tools

- .NET SDK 10
- [uv](https://docs.astral.sh/uv/). It installs Python 3.14.
- Node.js 24 and [pnpm](https://pnpm.io)
- Docker with Docker Compose and Buildx, to start the factory, for the fast runs and for the
  C++ code. The compiler, ROS 2, Gazebo and the C++ libraries are in an image.

## Checks

Run all checks before you open a pull request:

```sh
scripts/check-all.sh
```

Two checks run at the same time, and the output of a check comes when it ends. If a
check fails, the others continue, and the last lines have the name of each check that
failed. Ctrl+C stops all of them. The first time, all checks need approximately 7
minutes on a laptop, and later less than 5 minutes: the C++ check keeps finished
builds in `~/.cache/estafet`. You can delete this folder at any time.

There is also one script for each language, for example
`scripts/check-python.sh`. The automatic checks run the same scripts for each
pull request.

`scripts/check-runs.sh` does each scenario with all programs as a
[fast run](README.md#fast-runs). It fails if a run has a wrong end, or if a clock
step needs more than 15 ms on average in two runs. You can do other work on the computer
during the check: the waits for a free processor do not count, and the time of these waits
makes the limit higher, to at most 25 ms. The output of each run has these numbers. Linux
measures the waits. Where the check cannot read them, for example with Docker Desktop, the
full time counts and the limit stays at 15 ms.

It also does a run with a slow program, which must be over the limit, and runs with a missing or
stopped device, or without the Docker image of a device, which must end with an error that names
it. Then it starts the factory editor, and asks for its page with `curl`.

The tests of the ROS 2 plugin need the libraries of ROS 2. `scripts/check-csharp.sh`
runs them in the image of the scheduler, and `dotnet test` skips them on a computer
without ROS 2.

## Which runs a change needs

Each change needs `scripts/check-all.sh`. This does all scenarios as fast runs, also the
one with 12 parts. A change of a program or of the factory also needs runs in 3D:

| Change                   | Also necessary                                                                  |
| ------------------------ | ------------------------------------------------------------------------------- |
| A program or the factory | The short scenarios that use the change, for example `./start.sh bay --speed 2` |
| The grip of an arm       | The test with 20 picks, see [below](#work-on-one-program)                       |
| `start.sh`               | `./start.sh --window --stop-at-end`, and close the window during the run        |
| The stop of a program    | `scripts/check-failed-device.sh last-move local`, after a `./start.sh`          |
| The locks of the parts   | The test with 20 picks, and `storage`, `washing` and `two-areas` in 3D          |
| A release                | `scripts/check-3d-run.sh full-run`, which also checks the limits of the run     |

Do not do the scenario `full-run` in 3D for other changes. Only a change that has its
effect in a long run needs it, for example one for many transports at the same time.

With `--speed 2`, a run in 3D needs half of the time. Its results are the same, apart from
small differences of the times. Do no other work on the computer during such a run. The log shows the speed that it reached.

## Work on one program

- **Web page:** start a run, and then run `pnpm --filter @estafet/web run dev`.
  The page then shows each change of the code immediately.
- **Factory editor:** start `./start.sh --edit`, and then run
  `pnpm --filter @estafet/web run dev:editor`. A change of its
  [GraphQL schema](api/factory-editor/schema.graphql) starts in this file, and the program in
  `launcher/` reads the file.
- **GraphQL API:** the C# code makes the schema. After a change, run the tests
  of the scheduler with `UPDATE_SCHEMA=<path to api/scheduler/schema.graphql>`.
  This writes the file again.
- **Grip of an arm:** start the scenario `three-shapes` and wait until the run is
  done. This command then does 20 picks with each part:

  ```sh
  docker exec estafet-arm-2-1 /opt/estafet/bin/python -m estafet_ostrimek_t6.grip_test
  ```

## Support a new device

The scheduler has one plugin for each vendor. The [guide](docs/plugin-guide.md) explains how
to write one, from the template to the first run. A plugin can stay outside this repository.
Then you change nothing here, and the scheduler loads the plugin from the folder `plugins/`.

A plugin that becomes a part of Estafet needs these steps:

1. Put its project into `scheduler/src/`, and its tests into `scheduler/tests/`. Use
   the projects of the kit in place of its packages. Good examples are the plugins with
   [gRPC](scheduler/src/Estafet.Scheduler.Plugins.Ostrimek),
   [ROS 2](scheduler/src/Estafet.Scheduler.Plugins.Brontavel),
   [OPC UA](scheduler/src/Estafet.Scheduler.Plugins.Frasmark),
   [REST](scheduler/src/Estafet.Scheduler.Plugins.Okulavo),
   [REST with events](scheduler/src/Estafet.Scheduler.Plugins.Trolvanti),
   [SOAP](scheduler/src/Estafet.Scheduler.Plugins.Stavrack),
   [Modbus TCP](scheduler/src/Estafet.Scheduler.Plugins.Spulvana) and
   [text over TCP](scheduler/src/Estafet.Scheduler.Plugins.Grumholt).
2. Add the plugin to `BuiltInPlugins.cs` in `scheduler/src/Estafet.Scheduler`.
3. Put the program that simulates the device into `devices/`, in a folder with a name from
   the vendor and the model, for example `devices/frasmark-m5/`. Add it to the `Dockerfile`,
   to `docker-bake.hcl` and to the table in the [README](README.md#device-programs), and its
   name to `device_programs.py` in `launcher/`. There, the vendor and the model
   select the program. The factory editor takes the plugin, the type and the form of the
   address for a new device from the same place.

### Change the plugin development kit

The example plugin in [`plugin-kit/example/`](plugin-kit/example) is also the template: `dotnet new`
copies it and replaces the name `Acme`. So a change of the example changes each new plugin.
`scripts/build-plugin-kit.sh` makes the packages, and `scripts/check-plugin-kit.sh` does the steps of
the guide with them.

### Add a new type of machine

A new type of machine, for example an oven, also needs a model for the 3D
world. The type in the factory file selects the model. For the scheduler, the type is
only a name.

1. Describe the moving parts of the machine in `MACHINE_MOVEMENTS` in
   [`machine_movements.py`](common/python/src/estafet_common/machine_movements.py). A
   `Slide` moves on a straight way, and a `Turn` turns. Write them in the sequence from
   the body of the machine to the tool, because each part carries the next one.
   Position 0 is the start position. All moving parts must be above the arm there,
   and a part that goes down must be up again in less than 0.7 seconds. While the machine
   works, the parts must stay above the product. The parts of the CNC stay 0.12 m above the
   table, so a higher product looks as if the tool goes through it.
2. Add the model to `MACHINE_MODELS` in
   [`machine_models.py`](launcher/src/estafet_launcher/machine_models.py). It has the
   shapes that do not move, the shapes of each moving part and the position of the
   signal light. These are the simple shapes. A
   [detailed model](#change-how-a-device-looks) is not necessary.
3. Let the program of the machine show its state with `ShowMachineState` in
   [`api/world/world.proto`](api/world/world.proto): `WAITS` when it is ready for an
   order, `WORKS` during an order, and `ERROR` after a failed order. Keep the call open.
   Send the state at each change, every 2 seconds, and after a lost connection. An order
   does not wait for this call. Good examples are the `...StateDisplay` classes in
   [`frasmark-m5/`](devices/frasmark-m5/src/estafet_frasmark_m5/world_link.py),
   [`okulavo-s2/`](devices/okulavo-s2/src/world-link.ts) and
   [`spulvana-w2/`](devices/spulvana-w2/src/world_link.cpp).
4. Add the words for the machine and its work to the check of the general code in
   [`check-repository.sh`](scripts/check-repository.sh). The core of the scheduler must
   not have them.

The world program does the remaining work: it moves the parts while the machine works,
brings them back to the start, and sets the color of the signal light. The tests in
`launcher/` check that the moving parts of each type touch no part and no arm.

### Change how a device looks

A device has two models in the 3D world. The simple shapes in `launcher/` are for the
physics: other objects touch them. The detailed model in [`models/`](models) is only for
the eyes. A device without a detailed model shows its simple shapes.

The vendor and the model in the factory file select the folder. For example, the model
`M5` of the vendor `Frasmark` has the folder `models/frasmark-m5/`. A folder has the
project for [Blender](https://www.blender.org) 5.2 or later, and one exported file for
each part that moves alone:

| Object                                    | Exported files                                                                                                                                                                                                                                                                       |
| ----------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ |
| Machine                                   | `body.glb`, `light.glb` (the world program sets its color), and one file for each part in `MACHINE_MOVEMENTS`                                                                                                                                                                        |
| Arm                                       | `base.glb`, `turret.glb`, `upper_arm.glb`, `forearm.glb`, `hand.glb`, `palm.glb`, `left_finger.glb`, `right_finger.glb`                                                                                                                                                              |
| Vehicle                                   | `body.glb`, `left_wheel.glb`, `right_wheel.glb`                                                                                                                                                                                                                                      |
| Storage rack with its robot               | The rack: `cell.glb` for each cell, `end.glb`, `foot.glb`, `tie.glb`, `sign.glb`, `transfer.glb`, `floor_rail.glb`, `floor_rail_end.glb`, `top_rail.glb`, `top_rail_end.glb`. The robot: `chassis.glb`, `mast.glb` for each row, `head.glb`, `carriage.glb`, `stage.glb`, `fork.glb` |
| Rack: `rack/`, `bay/` or `reject/`        | `place.glb` for each place, `left_end.glb`, `right_end.glb`                                                                                                                                                                                                                          |
| Part, for example `block-steel-50x50x80/` | `body.glb`. The shape, the material and the size in millimetres are those in the products file                                                                                                                                                                                       |

You need Blender only to change a model, and not to start the factory.

1. Open the project. Each exported file is one collection with the same name. The
   collection `physics_shapes` shows the simple shapes as lines, and Blender does not
   export it. One unit is one metre. The origin is on the floor: below the place for the
   part in a machine and a rack, below the center of a vehicle, and below an arm that
   points straight up. A part has its origin in its center. In a storage rack, a cell
   has its origin where the part stands, and the carriage and the fork have it at the
   upper side of the fork.
2. Change the model. Keep its outside at the simple shapes, because other objects stop
   only there. The surface where the part stands must stay at a height of 0.45 m.
3. Save the project, and select _File > Export All Collections_. Each collection keeps
   its export settings. _+Y Up_ must be off, because Gazebo does not turn a model.
4. Run `scripts/check-python.sh`, and look at the result with `./start.sh --window`.

Use plain colors without pictures, and no scripts. A detailed device needs less than
40,000 triangles, so that the window is also fast on a laptop without a graphics card.

Blender can save the name of your home folder in the project. A check then fails. These
commands remove the name:

```sh
project=models/<name>/<name>.blend
HOME=/tmp blender --background --factory-startup --python-expr "import bpy
bpy.ops.wm.open_mainfile(filepath='$project', load_ui=False)
bpy.ops.wm.save_mainfile(compress=True)"
```

## Start the scheduler without the simulation

`start.sh` simulates each device, so its scheduler uses the simulated clock. The
scheduler can also use the clock of the computer, and then it needs only the
devices in the run file:

```sh
mkdir -p history plugins
docker run --rm --init --stop-timeout 40 --user "$(id -u):$(id -g)" \
  --publish 127.0.0.1:8080:8080 \
  --volume "$PWD/run.json:/run/estafet/run.json:ro" \
  --volume "$PWD/history:/var/lib/estafet" \
  --volume "$PWD/plugins:/opt/estafet-plugins:ro" \
  estafet-scheduler:local --Clock=real
```

A device can remember its orders after a run, so it does not do an order number
again. The numbers start with the seconds since the year 2000. If a run can have
more orders than seconds, also give the scheduler a file that keeps the largest
number, for example `--OrderNumbers=/var/lib/estafet/order-numbers`.

The web page then has no buttons for problems, because these belong to the world program.

[`api/run-file/example.json`](api/run-file/example.json) shows a run file. Give the
run a new name (`run`) before each start, because each run has its own history
file. A stop can need 40 seconds, because the active orders continue to their end.

Until now, nobody tested the scheduler with real devices. It has no safety
functions, and it cannot continue a run after an error. Do not use it to control
real robots.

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
