# Vehicles with VDA 5050

The messages between the fleet manager and the vehicles. They follow the standard
[VDA 5050](https://github.com/VDA5050/VDA5050) 3.0.1 for mobile robots. The folder
[`schemas/`](schemas) has the official definitions, and this file has only the rules
that they leave open. The folder [`examples/`](examples) has messages that the tests
of both sides use.

The messages go through an MQTT broker. The start command gives it an own network for
the fleet manager and the vehicles, so that no other program can reach them.

## Topics

`vda5050/v3/<vendor>/<name of the vehicle>/<topic>`. The messages have the same
vendor and the same name in the fields `manufacturer` and `serialNumber`.

| Topic            | Sender        | Quality of service | Contents                              |
| ---------------- | ------------- | ------------------ | ------------------------------------- |
| `order`          | Fleet manager | 0                  | A path, with an action at the end     |
| `instantActions` | Fleet manager | 0                  | A trigger, or a request for the state |
| `state`          | Vehicle       | 0                  | Each change, and one every 30 seconds |
| `connection`     | Vehicle       | 1, retained        | If the vehicle is connected           |

A vehicle first sends its connection `ONLINE`. The fleet manager then asks for its state
with the instant action `stateRequest`. Before this request, the vehicle sends no state,
because nobody can read it.

The field `timestamp` has the time on the clock of the run. The run starts at
1970-01-01T00:00:00Z.

## Orders

- An order has all its nodes and edges from the start on, and it has no update. All of
  them are released. The first node is where the vehicle stands.
- The last node is a dock. Its `nodeId` is the name of the dock, and `theta` is the
  direction of the vehicle in it.
- An edge has the orientation type `TANGENTIAL`. With the orientation 0, the vehicle
  drives forward, and with π it drives back.
- The last node has the action `waitForTrigger` with the blocking type `HARD` and the
  trigger type `FLEET_CONTROL`. The vehicle stands still until the fleet manager sends
  the instant action `trigger`. The order then ends.
- The vehicle takes a new order only when the last one ended.
- The same order again changes nothing. The vehicle then sends its state, so the fleet
  manager can send an order again when it gets no answer.

## State

- `loads` has the name of the part on the tray in the field `loadId`. The vehicle looks
  at its tray when it arrives at a dock and when it gets a trigger.
- `lastNodeId` is the name of the dock when the vehicle stands in one, also before the
  first order.
- A vehicle that cannot do its order sends an error with the level `FATAL`. It then
  stands still, and people must look at it.
- An order that the vehicle refuses gives an error with the level `WARNING`. Its
  references have the `orderId`.

The simulated vehicles do not support other actions, order updates, maps, zones and the
factsheet.
