# Wash machine with Modbus TCP

The API of a wash machine that washes one part at a time. It is like the interface of
a small industrial controller: a table of numbers with 16 bits, which are the
registers. The folder [`examples/`](examples) has one file for each type of message.
The tests of the wash and of its plugin use these files.

## Connection

- The scheduler opens one TCP connection, for example to `tcp://wash-1:502`. 502 is the
  standard port of Modbus TCP.
- It sends one request, and waits for the answer before it sends the next one.
- The wash has one connection at a time. When a new one comes, the wash closes the
  earlier one. Thus a broken connection that the wash cannot see does not block the
  scheduler.
- The wash sends nothing without a request. The scheduler reads the input registers one
  time in each second of the run.
- After a message that is not Modbus TCP, the wash closes the connection.

## Registers

The scheduler writes the holding registers, and reads the input registers. All
addresses start at 0. A number with 32 bits has its high word first.

| Holding register | Meaning                                             |
| ---------------- | --------------------------------------------------- |
| 0 and 1          | The number of the order                             |
| 2                | The number of the wash program                      |
| 3                | The command: 1 = start. The wash sets it back to 0. |

| Input register | Meaning                                                                                         |
| -------------- | ----------------------------------------------------------------------------------------------- |
| 0              | The state: 0 = ready, 1 = running, 2 = done, 3 = failed                                         |
| 1              | The remaining time of the active order in seconds, or 0                                         |
| 2 and 3        | The number of the active or the last order. It is 0 before the first order.                     |
| 4              | Why the wash refused the last start: 0 = it did not, 1 = busy, 2 = no part, 3 = unknown program |

## Orders

1. The scheduler writes the four holding registers in one request.
2. The wash answers when it made its decision. The input registers then show it.
3. If the input registers 2 and 3 have the number of the order, the wash accepted it, and
   the state is the state of this order. If not, register 4 has the reason of the refusal.

- The number of an order is from 1 to 2147483647, and it is unique, also in later runs.
- A start with a known order number does not start the wash again. The input registers show
  the state of the first order with this number. After a lost connection, the scheduler
  sends the same start again.
- The number of a refused order stays free, and a later start can use it.
- The wash does one order at a time. The work continues also without a connection.
- The state stays `done` or `failed` until the next accepted order. An order is failed only
  when the program of the wash stopped before the end, or lost the connection to its hardware.
- The remaining time is rounded up, so it is 0 only at the end. If the wash is late, the
  time stays at 0 until the order ends. A longer time than 65535 seconds shows as 65535.

When its program stops, the wash ends the active order first. An open connection then
stays for 3 more seconds, so that the scheduler can read the last state.

The API has no other times. The scheduler uses the time when it gets an answer. The wash
does not know the names of the parts: it only looks if a part is there.

## Messages

The API uses these functions of Modbus:

| Function | Name                     |
| -------- | ------------------------ |
| 3        | Read holding registers   |
| 4        | Read input registers     |
| 16       | Write multiple registers |

The wash has only one unit, so it does not look at the unit number, and gives it back in the
answer. A request that is not possible changes nothing and gets one of these exception
codes:

| Code | Name                 | Meaning                                                                            |
| ---- | -------------------- | ---------------------------------------------------------------------------------- |
| 1    | Illegal function     | The wash does not have this function.                                              |
| 2    | Illegal data address | One of the registers is not in the table.                                          |
| 3    | Illegal data value   | The request, the command or the order number is not valid.                         |
| 6    | Server device busy   | The wash cannot decide about the order now, for example because its program stops. |

After the code 6, the scheduler can send the same start again later. All other codes are
final for an order.

Each file in `examples/` has one message as bytes in the hexadecimal form. The first seven
bytes are the header: the number of the message, two bytes that are 0, the number of the
bytes that follow, and the unit.
