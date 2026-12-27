# CNC with OPC UA

The API of a CNC machine that works on one part at a time. An arm puts the part
into the machine before the start, and takes it out after the end.

The API is a selection of these standards. The folder [`nodesets/`](nodesets) has
their official definitions, and this file has only the rules that they leave open.

| Standard                                                             | Use                                      |
| -------------------------------------------------------------------- | ---------------------------------------- |
| [OPC 40501-1](https://reference.opcfoundation.org/specs/OPC-40501-1) | The machine tool and what it does        |
| [OPC 40001-1](https://reference.opcfoundation.org/specs/OPC-40001-1) | The list of the machines in a server     |
| [OPC 40001-3](https://reference.opcfoundation.org/specs/OPC-40001-3) | Where the job management of a machine is |
| [OPC 10031-4](https://reference.opcfoundation.org/specs/OPC-10031-4) | The start and the states of a job        |

The server speaks `opc.tcp` with the binary encoding, without encryption and
without a user name. In Estafet, only the programs of one run can reach it.

## Objects

The server has one machine. A program must find each object by its browse path, and
not by its node ID.

```text
Objects
└─ Machines
   └─ <name of the machine>              MachineToolType
      ├─ Identification                  Manufacturer, Model, SerialNumber, ProductInstanceUri
      ├─ Monitoring/MachineTool          OperationMode
      ├─ Production/ActiveProgram        Name, NumberInList, State
      └─ MachineryBuildingBlocks
         └─ JobManagement                JobManagementType
            ├─ JobOrderControl           StoreAndStart, JobOrderList
            └─ JobOrderResults           JobOrderResponseList, RequestJobResponseByJobOrderID
```

## Start a job

`StoreAndStart` starts a job. These fields of the job order have a meaning, and the
machine ignores all other fields:

| Field                                      | Contents                                                      |
| ------------------------------------------ | ------------------------------------------------------------- |
| `JobOrderID`                               | The order number as text, from "1" to "2147483647"            |
| `JobOrderParameters`, `ID` is `Program`    | The number of the program in the scenario file, as a `UInt32` |
| `MaterialRequirements[0]`, `MaterialLotID` | The name of the part, for example "B1"                        |

An order number is unique, also in later runs. A second call with the same number
does not start a second job. It returns "no error", and the job has the state of the
first call.

`ReturnStatus` is 1 when the machine has the job. The standard leaves the bits from
33 on free, so a refusal also has one of them. The number stays free, and a later call
can use it.

| Bits     | Meaning                                                           |
| -------- | ----------------------------------------------------------------- |
| 0        | No error                                                          |
| 32       | The request is not valid                                          |
| 4 and 33 | The machine is busy with a different job                          |
| 4 and 34 | The part is not in the machine                                    |
| 4 and 35 | The program is unknown                                            |
| 4 and 36 | The machine cannot start now, and the same call can succeed later |

## Follow a job

`JobOrderResponseList` has one response for each of the last 10 jobs. A program
subscribes to this variable. It gets the present value immediately, and a new one for
each change of a state. The queue of the monitored item must keep at least 3 values,
because the first two states can come together.

Use a short publishing interval, for example 10 ms, and a keep-alive after some
intervals. With an interval of 0, the server sends no keep-alive. The requests of the
client then become too old during a long job, and the end of the job comes late.

After a lost connection, a program calls `StoreAndStart` again with the same number and
subscribes again. `RequestJobResponseByJobOrderID` gives the response of
any job since the start of the server.

| State of the order | `JobState[0]`, `StateNumber` and `StateText` |
| ------------------ | -------------------------------------------- |
| accepted           | 2, `AllowedToStart`                          |
| running            | 3, `Running`                                 |
| done               | 5, `Ended`                                   |
| failed             | 6, `Aborted`                                 |

A job goes from `AllowedToStart` to `Running`, and then to `Ended` or `Aborted`.
`JobState` has only this one entry, with an empty browse path. `JobResponseData` has
these parameters:

| `ID`                   | Contents                                                             |
| ---------------------- | -------------------------------------------------------------------- |
| `AcceptedAt`           | When the machine accepted the job, as a `Double`                     |
| `EndedAt`              | When the job became `Ended` or `Aborted`, as a `Double`              |
| `ReasonForStateChange` | Why the job is `Aborted`, as a `LocalizedText`. OPC 40001-3 names it |

All times are in seconds on the clock of the run. The fields `StartTime` and `EndTime`
of the standard need a date, so the machine does not use them.

## Examples

The folder [`examples/`](examples) has one job order and its responses, in the JSON
encoding of OPC UA. The tests of both sides of this API use them.

## Origin of the definitions

The files in `nodesets/` come from
[OPCFoundation/UA-Nodeset](https://github.com/OPCFoundation/UA-Nodeset), commit
`2173932ca3cf71d23488a0c3412e6beb2297683d`, without a change. They have the
[MIT license](nodesets/LICENSE) of the OPC Foundation.
