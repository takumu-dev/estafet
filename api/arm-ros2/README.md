# Arm with ROS 2

The API of an arm that moves one part at a time between the places in its reach. It
is the action [`MovePart`](estafet_arm_interfaces/action/MovePart.action) with the name `move_part`, in the
namespace of the arm, for example `/arm_1/move_part`.

The folder [`estafet_arm_interfaces/`](estafet_arm_interfaces) is a ROS 2 package, so
other ROS 2 programs can also use the action. The file has the fields, and this
document has only the rules.

## Start an order

- A goal is an order. Its number is unique, also in later runs.
- A goal with a known order number does not do the work again. It gets the result of
  the first goal, also after a lost connection.
- The arm does one order at a time.
- The arm rejects each request to cancel a goal, so that it does not stop with a part
  in the air.

ROS 2 cannot give a reason when an arm rejects a goal. The arm therefore accepts each
goal. When it refuses the order, the goal ends immediately, and the result has the
reason. The number of a refused order stays free, and a later goal can use it. The
arm refuses an order when

- the number is not positive,
- the arm does not have one of the places, or
- the arm is busy with a different order.

## Follow an order

| State of the order | State of the goal | `failure` in the result |
| ------------------ | ----------------- | ----------------------- |
| accepted, running  | `EXECUTING`       |                         |
| done               | `SUCCEEDED`       | Empty                   |
| failed             | `SUCCEEDED`       | The reason              |

A failed order does not abort its goal, because some client libraries give no result
of an aborted goal. The reason would then be lost. The goal is `ABORTED` only when the
arm program ends without a result, and the order is then also failed.

Only the state of the goal and its result say how the order goes. The feedback shows
what the arm does now, and the first messages can be missing. No program can depend on
them.

The arm tries to take a part three times. An order also fails when the part is not in
its place, when the arm loses it, or when it is not in the target at the end.

All times are in seconds on the clock of the run. In a fast run, the arm tells the
clock that it sent one report when the order runs, and two when the order ended.

## Lost connection

ROS 2 has no connection between two programs. The scheduler sees that the arm is away
when the action has no server. It then waits for the server, and sends the same order
again.
