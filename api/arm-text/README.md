# Arm with text commands

The API of an arm that moves one part at a time between the places in its reach. It is
like the interface of an older robot controller: short lines of text over TCP. The
folder [`examples/`](examples) has one file for each type of line. The tests of the arm
and of its plugin use these files.

## Connection

- The scheduler opens one TCP connection, for example to `tcp://arm-3:4001`.
- It sends one command in each line, and the arm answers each command with one line. The
  scheduler waits for the answer before it sends the next command.
- The text is ASCII, and each line ends with CR and LF. The files in `examples/` have
  only LF.
- A line has a maximum of 200 characters. After a longer one, the arm closes the
  connection.
- The arm has one connection at a time. When a new one comes, the arm closes the earlier
  one. Thus a broken connection that the arm cannot see does not block the scheduler.
- The arm sends nothing without a command. The scheduler asks for the state one time in
  each second of the run.

One space is between two words of a command. The arm does not see a difference between
small and capital letters, and it answers in capital letters. The names of parts and
places have no spaces.

## Commands

| Command                       | Answer                                | Meaning                                                       |
| ----------------------------- | ------------------------------------- | ------------------------------------------------------------- |
| `MOVE 17 FEET-1 BAY-3 DOCK-1` | `OK` or `ERROR 1 BUSY`                | Move the part FEET-1 from the place BAY-3 to the place DOCK-1 |
| `STATE 17`                    | `RUNNING`, `DONE`, `FAILED 3 NO PART` | The state of the order 17                                     |

- 17 is the number of the order. It is from 1 to 2147483647, and it is unique, also in
  later runs.
- `OK` says that the arm accepted the order, and the state is then `RUNNING`. The move
  continues also without a connection.
- A `MOVE` with a known order number gets `OK` again, and the arm does not move the part a
  second time. After a lost connection, the scheduler sends the same command again, and
  then asks for the state.
- The number of a refused order stays free, and a later command can use it.
- The arm does one order at a time.

## Codes

A number and a short text follow the words `ERROR` and `FAILED`. `ERROR` refuses a
command, and nothing moves. `FAILED` is the end of an order.

| Code | Text            | After    | Meaning                                                          |
| ---- | --------------- | -------- | ---------------------------------------------------------------- |
| 1    | `BUSY`          | `ERROR`  | The arm does a different order.                                  |
| 2    | `UNKNOWN PLACE` | `ERROR`  | The arm does not have one of the two places.                     |
| 3    | `NO PART`       | `FAILED` | The part is not in the place where the move starts.              |
| 4    | `PICK MISSED`   | `FAILED` | The arm did not get the part with three picks.                   |
| 5    | `PART LOST`     | `FAILED` | The part fell out of the hand.                                   |
| 6    | `NOT IN PLACE`  | `FAILED` | After the move, the part is not in the place where it must be.   |
| 7    | `OUT OF REACH`  | `FAILED` | The arm cannot go to the part or to the place.                   |
| 8    | `ARM FAULT`     | `FAILED` | The joints, the fingers or the program of the arm have an error. |
| 9    | `STOPPING`      | Both     | The program of the arm stops. It accepts no more orders.         |
| 10   | `UNKNOWN ORDER` | `ERROR`  | The arm has no order with this number.                           |
| 11   | `SYNTAX`        | `ERROR`  | The line is not a command of this API.                           |

After `ERROR 9 STOPPING`, the scheduler can send the same order again later, because the
program can start again. All other errors are final for an order.

When its program stops, the arm ends the active order first. An open connection then stays
for 3 more seconds, so that the scheduler can ask for the last state.

The API has no times. The scheduler uses the time when it gets an answer.
