"""The messages of VDA 5050. See api/vda5050/. The names of the fields are those of the standard."""

from dataclasses import dataclass
from datetime import UTC, datetime
from typing import Any, Literal

import msgspec

VERSION = "3.0.1"
# All points of the factory are on one map.
MAP = "factory"

type ActionStatus = Literal["WAITING", "RUNNING", "FINISHED", "FAILED"]
type ConnectionState = Literal["ONLINE", "OFFLINE", "CONNECTION_BROKEN"]


class _Fields(msgspec.Struct, kw_only=True, rename="camel"):
    """The names in the messages are in camel case."""


class ActionParameter(_Fields):
    """One setting of an action."""

    key: str
    value: Any


class Action(_Fields):
    """Something that the vehicle must do at a node, or immediately."""

    action_type: str
    action_id: str
    action_parameters: tuple[ActionParameter, ...] = ()


class NodePosition(_Fields):
    """Where a node is."""

    x: float
    y: float
    map_id: str
    theta: float | None = None


class PathElement(_Fields):
    """What nodes and edges have. Together, they have one sequence of numbers."""

    sequence_id: int
    released: bool
    actions: tuple[Action, ...]


class Node(PathElement):
    """A point of an order."""

    node_id: str
    node_position: NodePosition


class Edge(PathElement):
    """The line between two nodes."""

    edge_id: str
    orientation_type: str = "TANGENTIAL"
    orientation: float = 0.0


class Order(_Fields):
    """A path, and the action at its end."""

    order_id: str
    order_update_id: int
    nodes: tuple[Node, ...]
    edges: tuple[Edge, ...]


class InstantActions(_Fields):
    """Actions that the vehicle must do now."""

    actions: tuple[Action, ...]


@dataclass(frozen=True, slots=True)
class Refusal:
    """Why the vehicle does not do an order or an action. The type is one of the standard."""

    type: str
    reason: str


def read_order(payload: bytes) -> Order | Refusal:
    """Read an order. The vehicle does not know all fields of the standard."""
    try:
        return msgspec.json.decode(payload, type=Order)
    except msgspec.DecodeError as error:
        return Refusal("VALIDATION_FAILURE", str(error))


def read_instant_actions(payload: bytes) -> InstantActions | Refusal:
    """Read the actions that the vehicle must do now."""
    try:
        return msgspec.json.decode(payload, type=InstantActions)
    except msgspec.DecodeError as error:
        return Refusal("VALIDATION_FAILURE", str(error))


class Header(_Fields):
    """The first fields of each message."""

    header_id: int
    timestamp: str
    version: str
    manufacturer: str
    serial_number: str


class ConnectionBody(_Fields):
    """Tells if the vehicle is connected."""

    connection_state: ConnectionState


class NodeState(_Fields):
    """A node where the vehicle was not yet."""

    node_id: str
    sequence_id: int
    released: bool = True


class EdgeState(_Fields):
    """An edge that the vehicle did not drive to its end."""

    edge_id: str
    sequence_id: int
    released: bool = True


class RobotPosition(_Fields):
    """Where the vehicle is."""

    x: float
    y: float
    theta: float
    map_id: str = MAP
    localized: bool = True


class Load(_Fields):
    """The part on the tray."""

    load_id: str


class ActionState(_Fields):
    """How far an action is."""

    action_id: str
    action_type: str
    action_status: ActionStatus


class PowerSupply(_Fields):
    """The battery. The simulated one is always full."""

    state_of_charge: float = 100.0
    charging: bool = False


class ErrorReference(_Fields):
    """What an error is about."""

    reference_key: str
    reference_value: str


class Error(_Fields):
    """Something that the vehicle cannot do."""

    error_type: str
    error_level: Literal["WARNING", "FATAL"]
    error_description: str
    error_references: tuple[ErrorReference, ...] = ()


class SafetyState(_Fields):
    """The safety devices. The simulated vehicle has none."""

    active_emergency_stop: str = "NONE"
    field_violation: bool = False


class StateBody(_Fields):
    """All that a vehicle says about itself, without the header."""

    order_id: str
    order_update_id: int
    last_node_id: str
    last_node_sequence_id: int
    node_states: tuple[NodeState, ...]
    edge_states: tuple[EdgeState, ...]
    driving: bool
    mobile_robot_position: RobotPosition
    loads: tuple[Load, ...]
    action_states: tuple[ActionState, ...]
    instant_action_states: tuple[ActionState, ...]
    errors: tuple[Error, ...]
    power_supply: PowerSupply = msgspec.field(default_factory=PowerSupply)
    operating_mode: str = "AUTOMATIC"
    safety_state: SafetyState = msgspec.field(default_factory=SafetyState)


def timestamp_of(seconds: float) -> str:
    """Return the time on the clock of the run as text. The run starts in the year 1970."""
    time = datetime.fromtimestamp(round(seconds, 3), UTC)
    return time.isoformat(timespec="milliseconds").replace("+00:00", "Z")


def encode(header: Header, body: StateBody | ConnectionBody) -> bytes:
    """Return the text of a message."""
    return msgspec.json.encode(msgspec.to_builtins(header) | msgspec.to_builtins(body))
