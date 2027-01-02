# Estafet

Estafet is a simulated robot factory. Robots pass parts between machines, and
one scheduler plans the work to get the shortest total time. Each machine and
each robot has its own API, and the scheduler controls the factory only through
these APIs.

![The factory of the scenarios in the 3D world: the bay on the left, the area of the CNC machine and the wash machine at the back, and the storage rack with the inspection machine on the right](docs/images/factory.png)

The project is at its start. Before version 1.0, the files and the interfaces can still change, and the
[releases](https://github.com/takumu-dev/estafet/releases) say what you must do then. The factory
`small` has three areas: one with an inspection machine, one with a CNC machine and a wash machine,
and the bay, where parts come into the factory and leave it. Each area has an arm, and two vehicles
take the parts from one area to another. A robot puts parts into a high storage rack
beside the inspection machine and takes them out. The scheduler plans all steps before the start,
and more than one device works at the same time.

## Start

You need Linux, a graphics processor and Docker with Docker Compose and Buildx. The images
need about 10 GB, and the first start takes some minutes. Estafet was tested on a laptop with an Intel
Core Ultra 5 225U processor, 16 GB of memory, no separate graphics card, and Manjaro Linux.

```sh
git clone --branch main https://github.com/takumu-dev/estafet.git
cd estafet
./start.sh
```

The branch `main` has the newest release. The [changelog](CHANGELOG.md) says what changed.

Then open <http://localhost:8080>. The [web page](#web-page) shows the plan beside the actual run.
Ctrl+C stops the run. An active movement of an arm ends first.

Without a name, the command does the scenario `one-part`: one part goes through one inspection, in
approximately one minute. The scenario `full-run` has 12 parts for four toy robots, and needs
approximately one hour in 3D:

```sh
./start.sh full-run
```

Do no other heavy work on the computer during a run in 3D, because the devices can then be late.

> [!WARNING]
> Do not open the ports of Estafet to a network, for example with a proxy or a tunnel. The pages have no
> user accounts, so each person who can open them can also change the run and the factory files. See
> [security](#security).

| Command                     | Effect                                                  |
| --------------------------- | ------------------------------------------------------- |
| `./start.sh two-areas`      | Uses a different file from `scenarios/`                 |
| `./start.sh --window`       | Also opens the 3D window of Gazebo                      |
| `./start.sh --fast`         | Does the run without 3D, in seconds                     |
| `./start.sh --speed 2`      | Does the run in 3D two times as fast                    |
| `./start.sh --stop-at-end`  | Stops when the run ends or cannot start                 |
| `./start.sh --factory NAME` | Uses a different file from `factories/`                 |
| `./start.sh --edit`         | Starts the [factory editor](#factory-editor), not a run |
| `./start.sh --help`         | Shows all options                                       |

The option `--fast` is not possible together with `--window` or `--speed`.

To remove Estafet, delete its folder and its Docker images:

```sh
docker image rm $(docker image ls --quiet --filter "reference=estafet-*")
```

After an update, Docker also keeps the older images, but without a name. It keeps a cache of the builds
too. The commands `docker image prune` and `docker builder prune` remove these, but also those of your
other projects.

A device can be missing at the start, for example because its address in the factory file
is wrong. The run then shows a warning with this address after 30 seconds, and waits for the
device. With `--stop-at-end`, it ends with an error after 60 seconds. If the
program of a device does not start at all, a fast run needs 2 to 3 minutes for this. When you close the 3D
window, the run continues.

In the 3D window, a machine moves its tool, its measuring head or its spray arm while it
works, and its signal light shows its state:

| Light  | Meaning                                                              |
| ------ | -------------------------------------------------------------------- |
| Green  | The machine works on a part                                          |
| Yellow | The machine waits for an order                                       |
| Red    | The last order failed, or the program of the machine does not answer |

In the scenario `washing`, arm 1 takes two parts from the CNC to the wash, and a third part
only to the wash.

A part can also start and end in the storage rack. The scenario `storage` shows this:
the robot of the rack and the arm pass each part through two transfer places, one for
each direction.

The bay has 15 places on three racks around its arm. In the scenario `bay`, two parts
come into the factory there. One of them goes to the CNC and the inspection and leaves the factory at
the bay again, and the other one ends in the storage rack.

Arm 2 has 6 reject places with a red surface. A part that is not good any more goes to one
of them, and the run continues without it.

The file in `factories/` has the position of each object. If you change a
position, the object moves in the 3D world at the next start, and the vehicles get
new paths. The file also has the number of rows and columns of the rack. For each
device, it has the vendor, the model, the plugin of the scheduler, the address and, for
an arm, a machine or a storage robot, the parts that it accepts. The vendors and the
models are not real. The start command checks the file, and explains each error in one
sentence. You can change the file in a text editor or in the [factory editor](#factory-editor).

Each run has a folder in `runs/`, with a SQLite file of its plan and its orders,
and with all data that is necessary to do the run again. The folder does
not have a copy of the programs: it has the ID of each Docker image, and the checksums of each
[plugin from other people](#plugins-from-other-people). The view `process` in this file
has the start, the end and the state of each process, and the time since the last process of the
same part. For example, this is the time between the cut and the wash:

```sh
sqlite3 -header -column runs/<name>/*.sqlite "SELECT * FROM process"
```

## Web page

The page of a run shows why the scheduler selected each plan, and what really happened:

![The web page during a run: the timeline has the plan and the actual run of each device and each vehicle](docs/images/run-page.png)

- **Timeline:** the plan beside the actual run, with one row for each device and each vehicle. A line
  marks each new plan.
- **Plans:** each plan with its reason. If the scheduler found no new plan, the list says why.
- **Time between two processes:** how long each part waits, for example from the CNC to the wash,
  with the two [limits](#plan) of the products file.
- **Parts:** the state and the place of each part, and why a part is rejected.
- **Devices, vehicles and steps:** the model and the state of each device and each vehicle, and the
  times of all steps.

You can open the page at any time during the run. It always shows the full run from the start.

With a button, you can add a part during the run. The scenario `full-run` has one spare part of
each type for this:

```yaml
spare_parts:
  - { product: feet, quantity: 1, destination: bay }
  - { product: body, quantity: 1, destination: storage }
  - { product: head, quantity: 1, destination: storage }
```

A spare part stands at its place from the start. The scheduler does nothing with it before you add it,
and the run does not wait for it. After that, the scheduler makes a [new plan](#new-plan-during-a-run),
and the part does all its steps.

You can also cause a problem during the run: a machine is 3 minutes slower, or a vehicle stops for
1 minute. The problem comes in the active process or trip, or in the next one. Each device can have
one problem at a time. The page sends the problem to the world program, and the scheduler gets no
message about it. It only sees that a step is late, and makes a new plan when this moves other steps.
The timeline marks each problem in the row of its device. In a fast run, a vehicle stops directly
before the end of its trip.

> [!NOTE]
> A step that is late by more than `longest_delay` of the factory file fails, and the run then ends
> with an error. The standard value is 10 minutes, so one problem is not enough for this. Many stops
> in one trip are.

The buttons also operate with `--fast`, but such a run is short.

## Factory editor

The factory editor is a web page that shows a factory from above. There, you change the factory with
the mouse, and you do not need a text editor. It needs no Gazebo and no graphics processor:

```sh
./start.sh --edit
```

Then open <http://localhost:8081>. The factory `small`, which all scenarios use, is the first
factory that you see, and nobody can change it there. Make a copy with a new name first. In the copy, you can:

- Move and turn machines, arms, docks, places and storage racks, add them and remove them
- Add and remove vehicles, and full areas with their arm
- Set the rows and the columns of a storage rack
- Set which shapes, materials, widths and masses each device accepts

When you select the vendor and the model of a device, the editor fills in the plugin and the
address. A circle shows how far each arm can reach.

The editor checks the factory after each change, with the same checks as the start command. It
marks each object that has an error, and explains the error in one sentence. You can save the factory
only when there is no error. The page also shows which scenarios the factory can do. After you
save, it shows the command that starts the factory. A run that is active does not change.

You can also use the keyboard: the arrow keys move the selected object by 5 cm, <kbd>R</kbd> turns it by
90 degrees, and <kbd>Delete</kbd> removes it.

The editor writes only into the folder `factories/`. It does not replace a file that changed after you
opened it. It keeps all fields of a file, also those that
it does not show, but not the comments.

## Products and orders

Three files describe a run. Each folder in `api/` has the schema that explains all fields:

| File                              | What it says                                                                   |
| --------------------------------- | ------------------------------------------------------------------------------ |
| [`products/`](api/products-file)  | What a factory can make: materials, parts with their steps, and products       |
| [`factories/`](api/factory-file)  | Where the machines, the robots and the places are, and which products it makes |
| [`scenarios/`](api/scenario-file) | What happens in a run: the stock, the orders and the problems                  |

The products file `products/toy-robot.yaml` has a toy robot with three parts:

```yaml
materials:
  plate: { shape: plate, size: [0.12, 0.05, 0.025], material: aluminum, mass: 0.4 }
programs:
  cnc: { 1: 120, 2: 240, 3: 180 } # The time of each program in seconds.
parts:
  feet: { from: plate, steps: [cnc/1, wash/1, inspection/1] }
products:
  toy-robot: { parts: { feet: 1, body: 1, head: 1 } }
```

A scenario says which pieces are in the factory at the start, and what people order. An order can
have a product or only a part:

```yaml
stock:
  plate: { count: 5, place: bay }
  block: 5 # A number alone is for pieces in a storage rack.
  tube: 5
orders:
  - { product: toy-robot, quantity: 2 } # Without a destination, the parts go to the bay.
  - { product: feet, quantity: 3, destination: storage }
```

Each order becomes parts of the run. A part has the name of its type and a number. Thus the two orders
make the parts `feet-1` to `feet-5`, `body-1`, `body-2`, `head-1` and `head-2`. The parts of a product
are separate, and nothing puts them together.

A scenario uses the products file of its factory. With the field `products`, it uses a different one. If
a name is wrong, the run does not start, and the error has the file and the field:

```text
toy-robot.yaml, $.parts.feet.from: There is no material plat.
```

## Plan

The planner has three goals, in this sequence: the fewest rejected parts, the fewest late
processes, and the shortest total time. A process is late when the part waited too long
before it. The products file has these time limits:

```yaml
time_limits:
  - { after: cnc, before: wash, planned: 480, maximum: 600 } # Seconds.
```

The planner keeps the planned time when this is possible. A part that waits longer than the
maximum time is a rejected part in the plan.

First, a simple rule makes a complete plan: each device takes the part that waited for
the longest time. Then the solver [CP-SAT](https://developers.google.com/optimization/cp/cp_solver)
improves the plan. A separate check makes sure that each plan obeys the rules of the
factory. The first plan is ready in less than 20 seconds. The same run always gets the same
plan. Only on a slow computer, the search can stop earlier, and the log then says this.

If two machines of one type are in the same area, the planner selects the best one for each
part. If they are in different areas, a part goes to the machine in its own area, or to the
first one in the factory file.

In the scenario `full-run` with 12 parts, the simple rule needs 98.5 minutes and rejects 3
parts. The plan of the solver needs 63.5 minutes and rejects no part. The SQLite file of
each run has this comparison:

```sh
sqlite3 -line runs/<name>/*.sqlite "SELECT * FROM plan"
```

### New plan during a run

The scheduler makes a new plan when something changes during the run:

- A step is so late that it moves another step by more than 5 seconds.
- A part arrives.
- A part is rejected: an inspection rejects it, or it waited longer than the maximum time. The
  part then goes to a reject place.

The new plan starts from the old one. First, the planner puts the change into the old plan.
Then the solver improves it. Each process that moves has a small cost, so that the plan
changes only when this makes the run shorter. The steps that started stay as they are.

The new plan is ready in less than 2 seconds. If it is not, the old plan continues. With
`--fast`, the run waits for the plan, so a slow computer gets the same plan. When a late step
has no new end time, the planner expects its end one minute later, again and again until the
step ends or comes to its maximum time. If a rejected part finds no free reject place, the
active orders end, and the run ends with an error.

A device can stay connected and never end its order. So each step has a maximum time: its time
in the plan when it starts, and the longest delay from the factory file:

```yaml
longest_delay: 600 # Seconds. This is also the value without this line.
```

When a step needs more, its order is failed, also when the device says a later end. No new
orders start, the other active orders end, and the run ends with an error. The run also ends
when a device never accepts an order. The device can still be active after this, so look at it
before you start the next run.

The table `plan` has each plan of a run and its reason, and the table `part_arrival` has the time when
each new part arrived:

```sh
sqlite3 -header -column runs/<name>/*.sqlite "SELECT number, made_at, reason FROM plan"
```

If the time stopped the search for a plan, the column `stopped_by_time` has the value 1. The
same run can then get a different plan the next time. In a fast run, this occurs only on a slow
computer. In 3D, the times of the devices are also a little different each time. The table
`missed_plan` has each time when there was no new plan and the old one continued.

## Speed of the 3D world

A run in 3D needs approximately as long as in a real factory. With `--speed 2`, the clock
of the 3D world goes two times as fast, and all programs wait on this clock. The parts
move in the same way, and the times of the run stay the same, apart from small
differences. The log shows the setting and the speed that the run reached.

If the computer is too slow for the setting, the 3D world is slower, and the log says so.
The run then only needs more time. The largest setting is 2. At this speed, tests showed that
the arms hold all parts.

## Physics and locks

The 3D world is a simulation of the robots, and not a test of their grippers. Thus a part does not
fall by chance. This is physics:

- The motors, the weight and the speed of the arms, the vehicles and the storage robot
- The contacts of a part with the fingers, the fork, the trays and all surfaces
- The short fall of a part when an arm opens its hand 3 mm above a surface
- The first 5 mm when the fork lifts a part, and the last 5 mm when it puts the part down

This is not physics: a lock keeps each part on the object that holds it. The object can be a hand,
a fork, the tray of a vehicle, or a place in a rack or a machine.

- A hand gets the lock only when its fingers closed and the part is in the correct position between
  them. If not, the part stays in its place, and the arm tries again. After three picks, the order
  fails.
- A place or a tray gets the lock when the hand or the fork put the part down and the part stands
  still.
- A part never has two locks. Between two locks, only the physics moves it.

A small plugin of Gazebo in [`world/part-locks/`](world/part-locks) closes and opens all locks. The
world program sends it the [commands](api/part-locks/part_locks.proto), and decides when a part
gets a lock.

The log has a line for each lock that closes or opens, with the part, the object and the distance
from the correct position. A part that is too far from this position gets no lock, and the log
shows an error:

```sh
docker compose --project-name estafet logs world | grep "The part"
```

## Fast runs

With `--fast`, the same programs do the same scenario without Gazebo and without a
graphics processor. A run of 65 minutes then needs some seconds.

The world program then only knows which part is in which place, and each movement
of an arm, a storage robot or a vehicle takes the planned time from the factory file. The clock moves in steps
of 0.5 seconds, so a movement or a process always ends at one of these steps. It
stands still until the scheduler and all devices confirm that their work for this
time is complete. Thus the result does not depend on the speed of the computer.

A scenario can also say what goes wrong, for 3D and for fast runs:

```yaml
problems:
  - { part: feet-2, step: 2, extra_seconds: 240 } # The machine needs 4 minutes more.
  - { part: head-1, step: 1, inspection: rejected } # The part is not good.
```

The scheduler does not read these problems. It gets to know them only from the
devices, when they occur.

An order can also arrive during the run. The time is in seconds after the start of the first
plan, and the scheduler does not know the parts of the order before it:

```yaml
orders:
  - { product: head, quantity: 2, destination: storage, time: 600 }
```

| Scenario        | What changes the plan                                                       |
| --------------- | --------------------------------------------------------------------------- |
| `late-part`     | An inspection takes 5 minutes more than planned                             |
| `late-wash`     | The wash is late, and a part waits too long for it                          |
| `new-part`      | An order arrives                                                            |
| `rejected-part` | An inspection rejects a part                                                |
| `changes`       | The parts of `full-run`, with late steps, a new order and one rejected part |

## Plugins from other people

The scheduler can use a plugin that is not a part of Estafet, without a new build. So a factory
can also have devices of other vendors.

> [!WARNING]
> A plugin has all rights of the scheduler. It can read and change all data of your runs, and
> speak to all devices. Use only plugins from people whom you trust.

1. Copy the files of the plugin into a folder in `plugins/`. The folder has the name of the
   plugin, for example `plugins/acme/`. Copy the files, because a link to a different folder
   does not operate.
2. Get or build the Docker images that simulate the devices. The file
   `plugins/acme/simulated-devices.yaml` has their names. The start command never downloads an
   image.
3. Write the vendor, the model and the plugin into your factory file.

To write a plugin yourself, use the [plugin development kit](docs/plugin-guide.md).

The start command loads only the plugins that the factory file names, and shows a warning for each
one. If the scheduler cannot use a plugin, the start stops with the reason, for example that the
plugin is for a different version of the plugin interface. A plugin cannot replace one of Estafet with the
same name. The type of a machine must be `cnc`, `inspection` or `wash`, because only these have a
model for the 3D world.

## Security

No program is open to other computers. Only the web server of the page has a port, and only
this computer can connect to it. The page can change the run, and the factory editor can write
files. So the two also refuse the requests of other web sites that are open in your browser.

The pages have no user accounts and no passwords. Do not open their ports to a network: each person who
can connect can then add parts, cause problems in the run and change the factory files.

## Programs

```mermaid
flowchart LR
  page[Web page] --> proxy[Web server]
  proxy -- GraphQL --> scheduler[Scheduler]
  proxy -- Problems with REST --> world
  scheduler -- ROS 2 --> arm1[Arm 1]
  scheduler -- gRPC --> arm2[Arm 2]
  scheduler -- Text over TCP --> arm3[Arm 3]
  scheduler -- OPC UA --> cnc[CNC machine]
  scheduler -- Modbus TCP --> wash[Wash machine]
  scheduler -- REST --> inspection[Inspection machine]
  scheduler -- REST with events --> fleet[Fleet manager]
  scheduler -- SOAP --> storage[Storage robot]
  fleet -- VDA 5050 with MQTT --> vehicles[Two vehicles]
  world[World program, with or without Gazebo] -- simulated clock --> scheduler
  arm1 -- world link --> world
  arm2 -- world link --> world
  arm3 -- world link --> world
  cnc -- world link --> world
  wash -- world link --> world
  inspection -- world link --> world
  storage -- world link --> world
  vehicles -- world link --> world
```

The world link is the hardware of the devices: it has the motors and the
sensors. The scheduler has no connection to it. It also has no network connection
to the world program for the [REST API of the problems](api/problems/openapi.yaml), and does not use
this API. The web server in front of the two programs gives the requests of the page to the world
program.

The scheduler asks the fleet manager to take a part from one area to another, and
it does not speak to the vehicles. The fleet manager selects the vehicle and the
docks, calculates the paths from the factory file, and makes sure that the
vehicles do not block or touch each other. A vehicle waits at its dock until the
scheduler says that the arm loaded or unloaded the part.

The scheduler selects the cell for each part that goes into the storage rack: the free
cell with the shortest way from the transfer places. The storage robot only does the
move, and it refuses an order for a cell that is full, empty or unknown.

The scheduler also does not depend on the simulation. Its setting `Clock` selects
the time of a run:

| Value       | Time                                                             |
| ----------- | ---------------------------------------------------------------- |
| `simulated` | The clock of the world program. This is the standard value.      |
| `real`      | The clock of the computer. The scheduler needs no world program. |

This makes the scheduler ready for real devices, but nobody tested it with real
devices until now. See
[how to start it without the simulation](CONTRIBUTING.md#start-the-scheduler-without-the-simulation).

The scheduler knows no device API itself. A plugin translates the orders for the
devices of one vendor, and the factory file says which plugin each device uses. Thus a
new vendor needs [a new plugin](docs/plugin-guide.md), and no
change of the planner or of the other plugins. The plugin can be a part of Estafet, or
[come from other people](#plugins-from-other-people).

## Repository

| Folder        | Contents                                                                                                                                                          |
| ------------- | ----------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `api/`        | The [definitions of all APIs](api/README.md)                                                                                                                      |
| `common/`     | Code that the programs of one language share                                                                                                                      |
| `devices/`    | The [programs that simulate the devices](#device-programs)                                                                                                        |
| `docs/`       | The [guide for plugins](docs/plugin-guide.md), and rules for [code](docs/coding-conventions.md), [versions](docs/versioning.md) and [releases](docs/releasing.md) |
| `factories/`  | The factory files: all objects with their positions                                                                                                               |
| `launcher/`   | Checks the factory file, makes the 3D world and the list of programs from it, compares a run with its plan, and has the program of the factory editor             |
| `models/`     | How all objects look in the 3D world: Blender projects and the exported models                                                                                    |
| `plugin-kit/` | The example plugin and the template for a new one, see the [guide](docs/plugin-guide.md)                                                                          |
| `plugins/`    | The [plugins from other people](#plugins-from-other-people). Git ignores this folder                                                                              |
| `products/`   | The products files: materials, parts with their steps, and products                                                                                               |
| `scenarios/`  | The scenario files: the stock, the orders and the problems of a run                                                                                               |
| `scheduler/`  | The scheduler with its GraphQL API, in C#                                                                                                                         |
| `scripts/`    | The checks                                                                                                                                                        |
| `web/`        | The web pages of a run and of the factory editor, in TypeScript with React                                                                                        |
| `world/`      | The world program: it gives the clock and the world link, with Gazebo or with a simple calculation                                                                |

[How to contribute](CONTRIBUTING.md) lists the tools and the steps for a change.
[Security](SECURITY.md) says how to report a security problem.

### Device programs

Each device has its own program in `devices/`. The folder has a name from the vendor and the
model in the factory file, and the image, the package and the module have the same name.

| Folder             | Device             | API                                       | Language   |
| ------------------ | ------------------ | ----------------------------------------- | ---------- |
| `brontavel-b6/`    | Arm                | [ROS 2 action](api/arm-ros2/README.md)    | C++        |
| `frasmark-m5/`     | CNC machine        | [OPC UA](api/cnc-opcua/README.md)         | Python     |
| `grumholt-300/`    | Arm                | [Text over TCP](api/arm-text/README.md)   | Python     |
| `okulavo-s2/`      | Inspection machine | [REST](api/inspection/openapi.yaml)       | TypeScript |
| `ostrimek-t6/`     | Arm                | [gRPC](api/arm-grpc/arm.proto)            | Python     |
| `spulvana-w2/`     | Wash machine       | [Modbus TCP](api/wash-modbus/README.md)   | C++        |
| `stavrack-h20/`    | Storage robot      | [SOAP 1.1](api/storage-soap/storage.wsdl) | TypeScript |
| `trolvanti-fleet/` | Fleet manager      | [REST](api/fleet/openapi.yaml)            | TypeScript |
| `trolvanti-v1/`    | Vehicle            | [VDA 5050](api/vda5050/README.md)         | Python     |

## License

Estafet has the [Apache License 2.0](LICENSE).
