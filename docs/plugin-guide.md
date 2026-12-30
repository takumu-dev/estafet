# Write a plugin

A plugin lets the scheduler use the devices of one more vendor. You do not change
the scheduler, and you do not build it again. This guide goes from an empty
template to the first run, and then to a plugin for your own device.

> [!WARNING]
> A plugin has all rights of the scheduler. It can read and change all data of a run,
> and speak to all devices. Install only plugins from people whom you trust.

## What is in the kit

| Part                                           | What it does                                                        |
| ---------------------------------------------- | ------------------------------------------------------------------- |
| `Estafet.Scheduler.Plugins`                    | The plugin interface, and the rules for a lost connection           |
| `Estafet.Scheduler.Plugins.Testing`            | The standard tests, which each plugin must pass                     |
| `Estafet.Scheduler.RestConnections`            | Connections with REST, also with server-sent events                 |
| `Estafet.Scheduler.GrpcConnections`            | Connections with gRPC                                               |
| `Estafet.Scheduler.TcpConnections`             | Connections with plain TCP                                          |
| `Estafet.Scheduler.Plugins.Template`           | The template for a new plugin                                       |
| [`plugin-kit/example/`](../plugin-kit/example) | The example plugin. The template makes a copy of it with a new name |

## Make your first plugin

You need the .NET SDK 10, Docker with Docker Compose and Buildx, and a copy of this
repository. This guide uses the vendor `Norvell`. Use the name of your vendor in its
place. It must start with a capital letter, and have only letters and digits, because it is also
a name in the code. If the real name is different, for example `3M`, use `ThreeM` here, and write the
real name later into the list of products, `simulated-devices.yaml` and your factory file. Do the steps in a terminal in the folder of
this repository.

1. Build the kit, and install its template:

   ```sh
   scripts/build-plugin-kit.sh
   dotnet new install build/plugin-kit/Estafet.Scheduler.Plugins.Template.*.nupkg
   ```

   If the template is already installed, remove the old one before the second command:

   ```sh
   dotnet new uninstall Estafet.Scheduler.Plugins.Template
   ```

2. Make a new plugin in a folder beside this repository:

   ```sh
   dotnet new estafet-plugin --name Norvell --kit "$PWD/build/plugin-kit" --output ../norvell
   ```

   | Folder                            | Contents                                                               |
   | --------------------------------- | ---------------------------------------------------------------------- |
   | `../norvell/src/Norvell.Estafet/` | The plugin. It supports an invented inspection machine with a REST API |
   | `../norvell/tests/`               | The standard tests, and one test for the words of this API             |
   | `../norvell/device/`              | A small program that simulates the machine                             |

3. Run the tests. All of them pass, because the template is a complete plugin:

   ```sh
   (cd ../norvell && dotnet test)
   ```

4. Copy the plugin into the plugin folder. The folder must have the name of the plugin,
   in small letters:

   ```sh
   dotnet publish ../norvell/src/Norvell.Estafet --output plugins/norvell
   ```

5. Build the Docker image of the simulated machine. Its name must be the one in
   `plugins/norvell/simulated-devices.yaml`:

   ```sh
   dotnet publish ../norvell/device --output ../norvell/device/build
   docker build --tag norvell-eye-1:1.0 ../norvell/device
   ```

6. Copy the factory file `factories/standard.yaml` to `factories/norvell.yaml`. In the
   copy, change three lines of the machine `inspection-1`:

   ```yaml
   - name: inspection-1
     type: inspection
     vendor: Norvell
     model: Eye 1
     plugin: norvell
   ```

7. Start a run without the 3D world:

   ```sh
   ./start.sh one-part --factory norvell --fast --stop-at-end
   ```

   The start command shows a warning that the plugin `norvell` is not a part of Estafet.
   In less than one minute, the log has the line `The run is done at 54.5 seconds`.
   Without `--fast` and `--stop-at-end`, you see the same run in 3D on
   <http://localhost:8080>.

## Change it for your device

Do the steps in this order. The tests pass again after step 3, because the test device and the
plugin must have the same API.

1. **The products.** `NorvellPlugin.cs` has the list of vendors and models that you tested.
   The scheduler refuses a different one.
2. **The test device.** The class `TestEye` in the tests is a small server with the API of
   the device. Give it the API of your device. The standard tests tell it what to do, for
   example to refuse an order or to close the connection.
3. **The API.** `InspectionMachine.cs` sends an order and asks for its state. Send the
   requests of your device, and translate its words into the four states `Accepted`,
   `Running`, `Done` and `Failed`. A failed order always has a reason. Set `Result` only if the
   device tells if the part is good, as an inspection machine does.
4. **The settings.** `InspectionSettings.cs` has the settings that a person can write
   below `settings:` in the factory file. The names there have small letters and `_`.
5. **The simulated device.** Give the program in `device/` the same API, or use a program
   that your vendor has. See [the simulated device](#the-simulated-device).
6. **The names.** Write the new vendor, model and image into `simulated-devices.yaml`, into the
   commands and into the `README.md` of your plugin. In your factory file, start again from
   `factories/standard.yaml`, and change the entry of the device that yours replaces, also its
   `address`.
7. **The run.** Publish the plugin, build the image and start a run, as in the steps 4, 5 and 7 of
   [your first plugin](#make-your-first-plugin). Use a scenario that needs your device, for
   example `washing` for a wash machine.

### The rules

The standard tests check most of these rules:

- **An order has a number.** The plugin sends it to the device. When the same number
  comes again, the device must not do the work again. If your device has no order
  numbers, the plugin must find out in a different way if the device already does the
  order.
- **A lost connection does not end an order.** `ConnectionKeeper` connects again and sends
  the same order. After 30 seconds without an answer, the order is failed.
- **A state does not go back.** After a new connection, some devices accept the same order again.
  If the order was already `Running`, report `Running` and not `Accepted`. The standard tests do
  not check this.
- **A device can forget an order,** for example when it starts again. Return
  `ConnectionEnd.Lost`, and `ConnectionKeeper` sends the same order again. If a second start can
  damage the part, return a failed order with this reason.
- **A question holds the clock.** Take `IRunClock.Hold()` before the first question, and
  wait only with `WaitUntilAsync` of this hold. The clock of a fast run then stands
  still during each question. Do not use `Task.Delay` for a time of the run.
- **Ask often.** `ask_interval` is 1 second. With more than 2 seconds, the end of an order
  can come too late for the scheduler.
- **An error in the factory file is a sentence.** `Connect…` returns
  `Checked<…>.NotValid` with a reason. It does not wait for the device.
- **There is one public plugin class.** It has a constructor without parameters.

### A different kind of device

The template makes a plugin for a machine. For a different kind, use these names in the
plugin and in its tests:

| Device        | Interfaces                             | Function                                                 | Base class of the tests      |
| ------------- | -------------------------------------- | -------------------------------------------------------- | ---------------------------- |
| Machine       | `IMachinePlugin`, `IMachine`           | `ProcessAsync`                                           | `MachinePluginRules<…>`      |
| Arm           | `IArmPlugin`, `IArm`                   | `MoveAsync`                                              | `ArmPluginRules<…>`          |
| Storage robot | `IStorageRobotPlugin`, `IStorageRobot` | `StoreAsync`, `RetrieveAsync`                            | `StorageRobotPluginRules<…>` |
| Fleet manager | `IFleetManagerPlugin`, `IFleetManager` | `BringVehicleAsync`, `DriveAsync`, `ReleaseVehicleAsync` | `FleetManagerPluginRules<…>` |

In a factory file, the type of a machine must be `cnc`, `inspection` or `wash`, because
only these have a model for the 3D world.

### One plugin for each vendor

A plugin supports the devices of one vendor, because one company knows all of them and tests
them together. It can support more than one product and more than one kind of device: the
class then implements more than one plugin interface. If two products have different APIs,
write one class for each API, and select it with `DeviceEntry.Product`. Each API also gets
its own test class, which gives its product in `Product`.

There is one exception. If many vendors obey the same **full standard**, one plugin can
support this standard for all of them. A full standard says everything that the plugin needs:
how to start an order, its number, its states and its errors. Give this plugin the name
of the standard. Examples of something that is not a full standard are REST, gRPC, OPC UA
and Modbus: they only say how to send a message, and each vendor has its own messages.

## Connections

A connection library knows the rules that are the same for each device with this protocol,
for example the time limits. Your plugin only knows the messages of your device.

| Library           | Start with                                | Example in this repository                                          |
| ----------------- | ----------------------------------------- | ------------------------------------------------------------------- |
| `RestConnections` | `RestConnection.Open(address, realTime)`  | [`Okulavo`](../scheduler/src/Estafet.Scheduler.Plugins.Okulavo)     |
| with events       | `RestConnection.OpenEventsAsync`          | [`Trolvanti`](../scheduler/src/Estafet.Scheduler.Plugins.Trolvanti) |
| `GrpcConnections` | `GrpcConnection.Open(address)`            | [`Ostrimek`](../scheduler/src/Estafet.Scheduler.Plugins.Ostrimek)   |
| `TcpConnections`  | `new TcpConnection(host, port, realTime)` | [`Grumholt`](../scheduler/src/Estafet.Scheduler.Plugins.Grumholt)   |

Read the example first. It shows the form of an address, and how to translate an answer.

The template uses REST. For a different protocol, add its package to the plugin, and remove
`Estafet.Scheduler.RestConnections`. The package `Estafet.Scheduler.Plugins` must stay, because
it has the plugin interface. For example:

```sh
(cd ../norvell && dotnet add src/Norvell.Estafet package Estafet.Scheduler.GrpcConnections)
```

- **REST:** the names in the JSON have small letters and `_`, and a time is a number of
  seconds. When the device refuses a request, its answer must be a JSON object with the
  field `message`. The status 503 means that the plugin must try again. Each other error
  ends the order. A stream of events needs a sign of life each 5 seconds, which is an event
  with the type `alive`. If your device has different rules, use the `HttpClient` of .NET.
- **gRPC:** also add the packages `Google.Protobuf` and `Grpc.Tools`, and the `.proto` file
  of your device.
- **TCP:** you write the bytes of a question and read the answer. Only one question at a
  time is possible. Read the address with `HostAddress.Read(address, "tcp")`. It has the form
  `tcp://wash-1:9100`. For lines of text, see
  [`LineConnection.cs`](../scheduler/src/Estafet.Scheduler.Plugins.Grumholt/LineConnection.cs).

The package `Estafet.Scheduler.Plugins.Testing` helps with the test device. Its servers use real
connections on your computer, and can close them:

- **HTTP, also gRPC:** your test device inherits `WebTestDevice`, as in the template.
- **Plain TCP:** write a server that inherits `TcpTestServer<…>`. `ReadAsync` returns the next
  request, or null when the plugin closed the connection. `Answer` returns the bytes of the
  answer. This server is not a test device itself. Your test device inherits `TestDevice`, has
  the server in a field, and gives it the calls of `Disconnect`, `Reconnect` and
  `ReconnectWithoutAnswers`. For lines of text, see
  [`LineServer.cs`](../scheduler/tests/Estafet.Scheduler.Plugins.Grumholt.Tests/LineServer.cs)
  and the class `TestArm` in
  [`GrumholtPluginTests.cs`](../scheduler/tests/Estafet.Scheduler.Plugins.Grumholt.Tests/GrumholtPluginTests.cs).

### Bring your own library

The kit does not have a library for each protocol. A plugin can bring its own one. For
example, for a device with MQTT:

```sh
(cd ../norvell && dotnet add src/Norvell.Estafet package MQTTnet)
```

`dotnet publish` copies the library into the folder of the plugin. Three rules apply:

- **Each plugin has its own copies.** Two plugins, or a plugin and the scheduler, can use
  different versions of the same library. Only `Estafet.Scheduler.Plugins` always comes from
  the scheduler. A copy in the folder of the plugin has no effect.
- **Copy all files.** The scheduler also needs the file with the end `.deps.json`. It stops at
  the start when a file is absent.
- **A library in machine code must be for Linux.** The scheduler operates in a Docker image
  with Ubuntu. The library is in the folder of the plugin or in this image, as those
  of ROS 2.

Catch the errors of the library where you call it, and return `ConnectionEnd.Lost` for a
lost connection. Then `ConnectionKeeper` connects again. Read the license of the library
before you give the plugin to other people.

## The simulated device

The file `simulated-devices.yaml` in the folder of the plugin names a Docker image for each
product. The [schema](../api/plugin-folder/simulated-devices.schema.json) explains each field.
Without this file, the plugin can only use the simulated devices of this repository.

With `address`, and for a machine also `type`, people can select your product in the
[factory editor](../README.md#factory-editor), and the editor fills in the plugin and the
address. Without them, they write the device into the factory file with a text editor.

`start.sh` starts this image in the same way as the programs of this repository. You can write
the program in each language. These are the rules:

- The first argument is the name of the device in the factory file. In a fast run, an arm and
  a storage robot also get `--planned-moves`.
- It has the address from the factory file. The name of the device is also the name of its
  computer, for example `http://inspection-1:8080`.
- The data of the run is in the file `/run/estafet/run.json`. The
  [schema](../api/run-file/run.schema.json) explains it.
- It follows the clock at `world-clock:50052` with `Follow` in
  [`clock.proto`](../api/clock/clock.proto). It confirms each time when its work for this
  time is complete. A fast run waits for each device.
- When it is ready, it makes the file `/tmp/ready`. Docker looks for it with the command
  `test`, so the image must have this command.
- It has the user number of the person who starts the run, and it can write only in `/tmp`.
- The hardware of the device is at `world-link:50051`, see
  [`world.proto`](../api/world/world.proto). An arm moves its joints there. A machine
  calls `StartProcess` when it starts to work. The answer has the planned problems of the scenario,
  and it is an error when there is no part in the machine. A machine also shows its state with
  `ShowMachineState`. Without this call, its light is red in the 3D world. The template does both.
- A person can make a machine slow on the web page. So a machine calls `GetDelay` at the end of its
  process. If the answer is more than 0 seconds, the machine works for this additional time, and then
  asks again. The template does this. A machine that does not ask operates at its normal speed, and
  the problem of the web page then has no effect.

A report can have the times that the device gives. The scheduler uses them only when the
devices follow the clock of the run.

## Use the plugin with a real device

The plugin does not know if a device is real. CONTRIBUTING explains how to start the scheduler
[without the simulation](../CONTRIBUTING.md#start-the-scheduler-without-the-simulation). Read the
warning there first: nobody tested the scheduler with real devices until now.

## Give the plugin to other people

Other people need the files in `plugins/norvell/` and the Docker images of the simulated
devices. They install both as in
[plugins from other people](../README.md#plugins-from-other-people).

The template also makes a NuGet package, for example for a list of your versions:

```sh
dotnet pack ../norvell/src/Norvell.Estafet --output ../norvell/build -p:Version=0.1.0
```

The scheduler cannot load this package. It needs the files of `dotnet publish`.

## Versions

A plugin operates with the version of the plugin interface for which you built it. Before
version 1.0 of the interface, the first two numbers must be the same. When a new version of
Estafet has a new interface, do these steps:

1. Build the kit again. A new plugin also needs the new template, see
   [your first plugin](#make-your-first-plugin).
2. In `Directory.Packages.props` of your plugin, set `EstafetVersion` and `InterfaceVersion` to
   the versions of the new kit. They are in the names of the files in `build/plugin-kit/`.
   Do this also for each package of the kit that you added with `dotnet add package`.
3. Run the tests, publish the plugin again, and build the image again.

[Versions](versioning.md) explains the numbers.

## If the start stops

| Message                                                         | What to do                                                                        |
| --------------------------------------------------------------- | --------------------------------------------------------------------------------- |
| The Docker image … is not on this computer                      | Build the image. Its name must be the one in `simulated-devices.yaml`             |
| … files with the end .deps.json, and not one                    | Copy all files that `dotnet publish` makes, and not only the plugin               |
| The start command has no simulated machine …                    | Use the same vendor and model in the factory file and in `simulated-devices.yaml` |
| the file … is missing                                           | The same                                                                          |
| … was built for the version … of the plugin interface           | Do the steps in [versions](#versions)                                             |
| … public classes that implement a plugin interface, and not one | Make the other classes `internal`                                                 |
| its folder must have the same name                              | Give the folder the name that the property `Name` returns                         |
| There are two plugins with the name …                           | A part of Estafet has this name. Use a different one                              |
| … did not answer in 60 seconds                                  | Compare the address in the factory file with the port of the device               |
