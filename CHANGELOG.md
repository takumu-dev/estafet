# Changelog

This file has the changes of each release. The [version rules](docs/versioning.md) say what the
numbers mean.

## Not released yet

### Breaking changes

**Scenario files have version 2.** They have a stock and orders, and no parts and routes. The start
command does not accept a file of version 1. Change your own files as follows:

1. Make a products file, for example `products/mine.yaml`. Look at
   [`products/toy-robot.yaml`](products/toy-robot.yaml) for the form.
   - Move `programs` and `time_limits` from the scenario into it, without a change.
   - Move each entry of `types` to `materials`, and give it a name in small letters.
   - Move the steps of each entry of `routes` to `parts`, with the name of the material in `from`.
2. Change the scenario:
   - Set `version: 2`, and write `products: mine`.
   - Write the number of pieces of each material into `stock`, also those for spare parts. The field
     `place` is the old `start` of the route.
   - Write one entry in `orders` for each entry of `parts`. The field `destination` is the old `end` of
     the route.
   - Write `spare_parts` in the same form as `orders`.
   - In the place of an entry in `arrivals`, write an own order with its `time`.
   - In `problems`, use the new names of the parts, for example `feet-1`.

**The factory `standard` has the name `small`.** If you use `--factory standard`, write `--factory small`.
A copy of the factory needs the field `products: toy-robot`, or each of its scenarios must have the field
`products`.

**Parts have different names.** A part has the name of its type and a number, for example `feet-1` and not
`A1`. Change your own programs if they look for the old names in the log, in the GraphQL API or in the
SQLite file.

**The run file has the field `products_file`,** and the table `run` of the SQLite file has a column with
the same name. A program that makes its own run file must write this field.

### New

- **Products files.** The folder `products/` says what a factory can make: materials, parts with their
  steps, and products with more than one part. The factory `small` makes toy robots.
- **Orders.** A scenario orders products or single parts. An order can arrive during the run.

## 0.1.0

This is the first release.

### What Estafet does

- **A factory in 3D.** Three arms, a CNC machine, a wash machine, an inspection machine, a high storage
  rack with a robot, and two vehicles pass parts to each other in a Gazebo world. Each arm is of a
  different vendor. All vendors and models are invented.
- **One scheduler.** It plans all steps for the shortest total time, and it obeys time limits, for example
  between the cut and the wash. It makes a new plan when a step is late, a part arrives or a part is
  rejected.
- **A different API for each type of device:** ROS 2, gRPC, text over TCP, OPC UA, Modbus TCP, REST, SOAP,
  and a fleet manager that speaks VDA 5050 to the vehicles.
- **Fast runs.** `./start.sh --fast` does the same scenario with the same programs in seconds, without
  Gazebo and without a graphics processor.
- **A web page for each run.** It shows each plan with its reason, the plan beside the actual run, the time
  between two processes, and the state of each part. With its buttons, you add a spare part, make a machine
  slow or stop a vehicle.
- **A factory editor.** With `./start.sh --edit`, you make a copy of the standard factory and change it with
  the mouse. The editor shows all errors before you save.
- **Plugins.** The scheduler loads plugins for other devices from the folder `plugins/`, without a new
  build. The [plugin guide](docs/plugin-guide.md) starts with a template. A plugin has all rights of the
  scheduler, so use only plugins from people whom you trust.
- **A record of each run.** The folder in `runs/` has all data to do the run again, and a SQLite file with
  each plan, order and process.

You need Linux, a graphics processor and Docker with Docker Compose and Buildx. The
[README](README.md#start) says how to start.

### The full run in 3D

This is the scenario `full-run` with 12 parts in the standard factory, at the speed of a real factory. The
computer was a laptop with an Intel Core Ultra 5 225U processor, 16 GB of memory and no separate graphics
card:

|                | First plan   | Actual run   | Simple rule  |
| -------------- | ------------ | ------------ | ------------ |
| Total time     | 63.5 minutes | 63.1 minutes | 98.5 minutes |
| Late processes | 0            | 0            | 4            |
| Rejected parts | 0            | 0            | 3            |

The average speed of the 3D world was 0.999 of real time. The simple rule gives each device the part that
waited for the longest time.

### Breaking changes

No older release exists. This section is for you only if you used the code before this release. Then change
your own files as follows.

**Factory files**

- Each arm, each machine, each storage robot and the fleet manager have `vendor`, `model`, `plugin` and
  `address`. The field `api` does not exist any more.
- The plugins have the names of the vendors. With an old name, the scheduler does not start:

  | Before         | Now         |
  | -------------- | ----------- |
  | `arm-grpc`     | `ostrimek`  |
  | `arm-ros2`     | `brontavel` |
  | `arm-text`     | `grumholt`  |
  | `cnc-opcua`    | `frasmark`  |
  | `fleet`        | `trolvanti` |
  | `inspection`   | `okulavo`   |
  | `storage-soap` | `stavrack`  |
  | `wash-modbus`  | `spulvana`  |

- Add places of the type `reject`. Without a free place of this type, a rejected part ends the run with an
  error.
- Each position must be from -50 to 50 metres.
- Two devices cannot have the same plugin, address and settings. Give each device its own address.
- A device cannot have the name `web-proxy` or `world-problems`.

**The start command**

- With `--stop-at-end`, a run ends with an error when a device needs more than 60 seconds to answer at the
  start.
- A step that needs more than its planned time and `longest_delay` ends the run with an error. Without this
  line in the factory file, the value is 600 seconds.
- The start command also needs Docker Buildx.

**Programs that write `run.json` without the start command**

- Add `accepted_types` to each arm and each machine.
- Add `arrival` to each part. It is `null` when the part is in the factory at the start.
- Add `obstacles`, `fleet`, `storage_robots`, `time_limits` and `longest_delay`. Without vehicles, `fleet`
  is `null`. Without a storage rack or a time limit, its list is empty. An example for the last one is
  `"longest_delay": 600`.

**Your own plugins**

- The version of the plugin interface is 0.7. Build your plugins again.
- Replace `Products` and `Connect` with the list and the function for the type of the device: `Arms` and
  `ConnectArm`, `Machines` and `ConnectMachine`, `StorageRobots` and `ConnectStorageRobot`, or
  `FleetManagers` and `ConnectFleetManager`.
- A plugin that waits for the clock uses a hold of the clock, and not the clock itself. The
  [coding conventions](docs/coding-conventions.md) explain this.
- Add `ReconnectWithoutAnswers()` to your test device. The standard tests do not build without it.

**Your own device programs**

- The start command finds a simulated program by the vendor and the model of the device. Put yours into the
  file `simulated-devices.yaml` of your plugin, as the [plugin guide](docs/plugin-guide.md) explains.
- A program that follows the clock of the world sends its name first.
- A fleet manager accepts "the vehicle is empty" (`unloaded`) also in the state `at_start`. The transport
  then ends, and the vehicle stays in its dock.
- A simulated machine calls `GetDelay` at the end of its process. If it does not, the button for a slow
  machine has no effect on it.

**Your copy of the repository**

- The device programs are now in `devices/`, for example `devices/ostrimek-t6/` and not `arm-grpc/`. Git
  leaves generated files in the old folders, so delete these folders. Docker also keeps the images with the
  old names until you delete them.
