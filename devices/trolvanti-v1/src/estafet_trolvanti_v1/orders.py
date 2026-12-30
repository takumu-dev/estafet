"""Checks the orders of the fleet manager. See api/vda5050/README.md."""

import math
from itertools import pairwise

from estafet_trolvanti_v1.messages import MAP, Edge, Order, PathElement, Refusal
from estafet_trolvanti_v1.trip import Leg, Point, Trip

_ANGLE_TOLERANCE = 0.001
# In metres. A shorter edge has no clear direction.
_SHORTEST_EDGE = 0.01


def _problem(order: Order) -> Refusal | None:
    """Return why the vehicle cannot read the path of an order."""
    nodes, edges = order.nodes, order.edges
    elements: tuple[PathElement, ...] = (*nodes, *edges)
    count = len(nodes)
    if (
        not nodes
        or [node.sequence_id for node in nodes] != list(range(0, 2 * count, 2))
        or [edge.sequence_id for edge in edges] != list(range(1, 2 * count - 1, 2))
    ):
        return Refusal("VALIDATION_FAILURE", "The numbers of the nodes and edges have a gap.")
    if order.order_update_id != 0 or not all(item.released for item in elements):
        return Refusal("UNSUPPORTED_PARAMETER", "The vehicle does not support order updates.")
    if any(node.node_position.map_id != MAP for node in nodes):
        return Refusal("UNKNOWN_MAP_ID", f"The vehicle has only the map {MAP}.")
    positions = [(node.node_position.x, node.node_position.y) for node in nodes]
    if any(math.dist(one, other) < _SHORTEST_EDGE for one, other in pairwise(positions)):
        return Refusal("VALIDATION_FAILURE", "Two nodes are at the same position.")
    return None


def _wait_of(order: Order) -> str | Refusal:
    """Return the name of the only action, which is the wait at the last node."""
    earlier: tuple[PathElement, ...] = (*order.nodes[:-1], *order.edges)
    if any(item.actions for item in earlier) or len(order.nodes[-1].actions) != 1:
        return Refusal("INVALID_ORDER_ACTION", "An order has one action, at its last node.")
    (action,) = order.nodes[-1].actions
    triggers = [item.value for item in action.action_parameters if item.key == "triggerType"]
    if action.action_type != "waitForTrigger" or triggers != [["FLEET_CONTROL"]]:
        return Refusal("INVALID_ORDER_ACTION", "The vehicle can only wait for the fleet manager.")
    return action.action_id


def _is_backward(edge: Edge) -> bool | None:
    """Tell how the vehicle drives on an edge, or None when it cannot do this."""
    if edge.orientation_type != "TANGENTIAL":
        return None
    if abs(edge.orientation) <= _ANGLE_TOLERANCE:
        return False
    return True if abs(abs(edge.orientation) - math.pi) <= _ANGLE_TOLERANCE else None


def trip_of(order: Order) -> Trip | Refusal:
    """Check an order, and return the way of the vehicle."""
    if (problem := _problem(order)) is not None:
        return problem
    wait = _wait_of(order)
    if isinstance(wait, Refusal):
        return wait
    points = [
        Point(node.node_id, node.node_position.x, node.node_position.y) for node in order.nodes
    ]
    legs: list[Leg] = []
    for edge, point in zip(order.edges, points[1:], strict=True):
        is_backward = _is_backward(edge)
        if is_backward is None:
            return Refusal("UNSUPPORTED_PARAMETER", "The vehicle drives only forward and back.")
        legs.append(Leg(edge.edge_id, point, is_backward))
    turn = order.nodes[-1].node_position.theta
    if turn is None:
        return Refusal("UNSUPPORTED_PARAMETER", "The last node needs a direction.")
    return Trip(order.order_id, points[0], tuple(legs), turn, wait)
