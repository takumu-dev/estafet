"""A vehicle obeys api/vda5050/README.md, the official schemas and the examples."""

import asyncio
import json
from collections.abc import Callable
from pathlib import Path
from typing import TYPE_CHECKING, Any

import msgspec
import pytest
from estafet_common import RunClock
from estafet_trolvanti_v1.messages import (
    Action,
    ActionParameter,
    ConnectionBody,
    ConnectionState,
    Header,
    InstantActions,
    Order,
    Refusal,
    StateBody,
    encode,
    read_instant_actions,
    read_order,
    timestamp_of,
)
from estafet_trolvanti_v1.orders import trip_of
from estafet_trolvanti_v1.trip import DriveFailure, Pose, Trip
from estafet_trolvanti_v1.vehicle import Vehicle
from jsonschema import Draft202012Validator

if TYPE_CHECKING:
    from conftest import FakeDriver, FakeTray, ReadExample

SCHEMAS = Path(__file__).parents[3] / "api/vda5050/schemas"
HEADER = Header(
    header_id=21,
    timestamp=timestamp_of(5.0),
    version="3.0.1",
    manufacturer="Trolvanti",
    serial_number="vehicle-2",
)
TRIGGER = InstantActions(actions=(Action(action_type="trigger", action_id="7-end-trigger"),))


def _check(schema: str, message: dict[str, Any]) -> None:
    definition = json.loads((SCHEMAS / f"{schema}.schema").read_text(encoding="utf-8"))
    Draft202012Validator(definition).validate(message)


def _message(state: StateBody) -> dict[str, Any]:
    """Return a state as the fleet manager gets it, after a check with the schema."""
    message: dict[str, Any] = json.loads(encode(HEADER, state))
    _check("state", message)
    return message


async def _settle() -> None:
    for _ in range(5):
        await asyncio.sleep(0)


async def _drive(driver: FakeDriver, points: int) -> None:
    for _ in range(points):
        driver.go_on.put_nowait(None)
        await _settle()


@pytest.fixture
async def end_states(
    vehicle: Vehicle,
    driver: FakeDriver,
    tray: FakeTray,
    order: Order,
    states: list[StateBody],
) -> dict[str, dict[str, Any]]:
    """The states of the example order on the road, at the dock, and after the trigger."""
    tray.parts["machining-dock-2"] = "B1"
    request = Action(action_type="stateRequest", action_id="state-request-1")
    await vehicle.take_actions(InstantActions(actions=(request,)))
    vehicle.take_order(order)
    await _settle()
    await _drive(driver, 1)
    drives = _message(states[-1])
    await _drive(driver, 1)
    tray.parts = {"inspection-dock-1": "B1"}
    await _drive(driver, 1)
    waits = _message(states[-1])
    tray.parts = {}
    await vehicle.take_actions(TRIGGER)
    assert driver.loads == ["B1"]
    return {"drives": drives, "waits": waits, "idle": _message(states[-1])}


@pytest.mark.parametrize("name", ["drives", "waits", "idle"])
def test_the_states_of_an_order_are_the_same_as_the_examples(
    name: str, end_states: dict[str, dict[str, Any]], example: ReadExample
) -> None:
    state, expected = end_states[name], example(f"state-{name}")

    # The position and the earlier actions are different in each run.
    same = (
        "orderId",
        "lastNodeId",
        "lastNodeSequenceId",
        "driving",
        "loads",
        "actionStates",
        "errors",
    )
    assert {key: state[key] for key in same} == {key: expected[key] for key in same}
    for key, field in (("nodeStates", "nodeId"), ("edgeStates", "edgeId")):
        assert [item[field] for item in state[key]] == [item[field] for item in expected[key]]


def test_the_trigger_is_in_the_state_after_it(
    end_states: dict[str, dict[str, Any]], example: ReadExample
) -> None:
    actions = end_states["idle"]["instantActionStates"]

    assert actions[-1] == example("state-idle")["instantActionStates"][-1]


async def test_the_first_state_has_the_dock_and_the_part_on_the_tray(
    vehicle: Vehicle, tray: FakeTray, states: list[StateBody], example: ReadExample
) -> None:
    tray.parts["machining-dock-2"] = "A1"
    actions = read_instant_actions(json.dumps(example("state-request")).encode())
    assert isinstance(actions, InstantActions)

    await vehicle.take_actions(actions)

    state = _message(states[-1])
    assert (state["orderId"], state["lastNodeId"]) == ("", "machining-dock-2")
    assert state["loads"] == [{"loadId": "A1"}]
    assert state["actionStates"] == []


async def test_the_vehicle_does_not_move_before_the_trigger(
    vehicle: Vehicle, driver: FakeDriver, order: Order, states: list[StateBody]
) -> None:
    vehicle.take_order(order)
    await _drive(driver, 3)
    next_order = msgspec.structs.replace(order, order_id="8-start")

    vehicle.take_order(next_order)

    error = _message(states[-1])["errors"][0]
    assert (error["errorType"], error["errorLevel"]) == ("OTHER_ORDER_ACTIVE", "WARNING")
    assert error["errorReferences"] == [{"referenceKey": "orderId", "referenceValue": "8-start"}]
    assert states[-1].order_id == "7-end"


async def test_the_same_order_and_the_same_trigger_change_nothing(
    vehicle: Vehicle, driver: FakeDriver, order: Order, states: list[StateBody]
) -> None:
    vehicle.take_order(order)
    vehicle.take_order(order)
    await _drive(driver, 3)
    vehicle.take_order(order)
    assert states[-1] == states[-2]

    await vehicle.take_actions(TRIGGER)
    await vehicle.take_actions(TRIGGER)

    assert states[-1] == states[-2]
    assert len(driver.loads) == 1
    assert states[-1].errors == ()


async def test_an_order_for_the_dock_where_the_vehicle_stands_has_only_the_wait(
    vehicle: Vehicle, tray: FakeTray, order: Order, states: list[StateBody]
) -> None:
    node = msgspec.structs.replace(order.nodes[-1], node_id="machining-dock-2", sequence_id=0)
    position = msgspec.structs.replace(node.node_position, x=0.35, y=3.35)
    node = msgspec.structs.replace(node, node_position=position)
    tray.parts["machining-dock-2"] = "B1"

    vehicle.take_order(msgspec.structs.replace(order, nodes=(node,), edges=()))
    await _settle()

    state = _message(states[-1])
    assert state["actionStates"][0]["actionStatus"] == "RUNNING"
    assert state["loads"] == [{"loadId": "B1"}]


async def test_an_order_that_starts_somewhere_else_is_refused(
    vehicle: Vehicle,
    driver: FakeDriver,
    order: Order,
    states: list[StateBody],
    example: ReadExample,
) -> None:
    driver.pose = Pose(4.35, -0.65, 1.57)

    vehicle.take_order(order)

    assert _message(states[-1])["errors"] == example("state-refuses")["errors"]
    assert driver.loads == []


async def test_a_trigger_without_a_wait_and_an_unknown_action_are_refused(
    vehicle: Vehicle, states: list[StateBody]
) -> None:
    pause = Action(action_type="startPause", action_id="pause-1")

    await vehicle.take_actions(TRIGGER)
    await vehicle.take_actions(InstantActions(actions=(pause,)))

    errors = _message(states[-1])["errors"]
    assert [error["errorType"] for error in errors] == ["INVALID_INSTANT_ACTION"] * 2
    assert [error["errorReferences"][0]["referenceValue"] for error in errors] == [
        "7-end-trigger",
        "pause-1",
    ]


async def test_a_vehicle_that_cannot_drive_needs_people(
    vehicle: Vehicle, driver: FakeDriver, order: Order, states: list[StateBody]
) -> None:
    driver.failure = DriveFailure("A wheel is lost.")
    vehicle.take_order(order)
    await _drive(driver, 1)

    state = _message(states[-1])
    assert state["errors"][0]["errorLevel"] == "FATAL"
    assert state["errors"][0]["errorDescription"] == "A wheel is lost."
    assert (state["driving"], state["actionStates"][0]["actionStatus"]) == (False, "FAILED")

    vehicle.take_order(msgspec.structs.replace(order, order_id="8-start"))

    assert states[-1].order_id == "7-end"
    assert [error.error_level for error in states[-1].errors] == ["FATAL", "WARNING"]


async def test_a_tray_that_does_not_answer_stops_the_vehicle(
    vehicle: Vehicle,
    driver: FakeDriver,
    tray: FakeTray,
    order: Order,
    states: list[StateBody],
) -> None:
    vehicle.take_order(order)
    await _drive(driver, 3)
    tray.failure = DriveFailure("The sensor is broken.")

    await vehicle.take_actions(TRIGGER)

    assert states[-1].errors[0].error_description == "The sensor is broken."
    assert states[-1].action_states[0].action_status == "FAILED"


async def test_the_vehicle_holds_the_clock_until_its_state_is_sent(
    clock: RunClock,
    vehicle: Vehicle,
    driver: FakeDriver,
    order: Order,
    states: list[StateBody],
) -> None:
    vehicle.take_order(order)
    idle = asyncio.create_task(clock.wait_until_idle())
    await _drive(driver, 2)
    assert not idle.done()

    await _drive(driver, 1)
    await idle

    assert states[-1].action_states[0].action_status == "RUNNING"


async def test_the_active_trip_ends_before_the_program_stops(
    vehicle: Vehicle, driver: FakeDriver, order: Order, states: list[StateBody]
) -> None:
    vehicle.take_order(order)
    stopping = asyncio.create_task(vehicle.stop(5.0))
    await _drive(driver, 3)

    await stopping

    assert states[-1].action_states[0].action_status == "RUNNING"


async def test_a_trip_that_does_not_end_fails_when_the_program_stops(
    vehicle: Vehicle, order: Order, states: list[StateBody]
) -> None:
    vehicle.take_order(order)

    await vehicle.stop(0.01)

    assert states[-1].errors[0].error_description == "The vehicle program stopped."


def test_the_example_is_a_trip(order: Order) -> None:
    trip = trip_of(order)

    assert isinstance(trip, Trip)
    assert (trip.order, trip.dock, trip.wait) == ("7-end", "inspection-dock-1", "7-end-wait")
    assert [leg.is_backward for leg in trip.legs] == [True, False, False]
    assert trip.turn == pytest.approx(1.5708)


def _with_node(order: Order, index: int, **changes: object) -> Order:
    nodes = list(order.nodes)
    nodes[index] = msgspec.structs.replace(nodes[index], **changes)
    return msgspec.structs.replace(order, nodes=tuple(nodes))


def _with_edge(order: Order, **changes: object) -> Order:
    edge = msgspec.structs.replace(order.edges[0], **changes)
    return msgspec.structs.replace(order, edges=(edge, *order.edges[1:]))


def _with_wait(order: Order, action_type: str, trigger: str) -> Order:
    parameters = (ActionParameter(key="triggerType", value=[trigger]),)
    action = Action(action_type=action_type, action_id="wait", action_parameters=parameters)
    return _with_node(order, -1, actions=(action,))


@pytest.mark.parametrize(
    ("change", "type_"),
    [
        (lambda order: _with_node(order, 1, sequence_id=3), "VALIDATION_FAILURE"),
        (lambda order: msgspec.structs.replace(order, nodes=(), edges=()), "VALIDATION_FAILURE"),
        (
            lambda order: _with_node(order, 1, node_position=order.nodes[0].node_position),
            "VALIDATION_FAILURE",
        ),
        (lambda order: _with_node(order, 1, released=False), "UNSUPPORTED_PARAMETER"),
        (
            lambda order: msgspec.structs.replace(order, order_update_id=1),
            "UNSUPPORTED_PARAMETER",
        ),
        (lambda order: _with_edge(order, orientation=1.0), "UNSUPPORTED_PARAMETER"),
        (lambda order: _with_edge(order, orientation_type="GLOBAL"), "UNSUPPORTED_PARAMETER"),
        (
            lambda order: _with_node(order, -1, node_position=order.nodes[1].node_position),
            "UNSUPPORTED_PARAMETER",
        ),
        (
            lambda order: _with_node(
                order,
                1,
                node_position=msgspec.structs.replace(order.nodes[1].node_position, map_id="moon"),
            ),
            "UNKNOWN_MAP_ID",
        ),
        (lambda order: _with_node(order, -1, actions=()), "INVALID_ORDER_ACTION"),
        (
            lambda order: _with_node(order, 1, actions=order.nodes[-1].actions),
            "INVALID_ORDER_ACTION",
        ),
        (lambda order: _with_wait(order, "pick", "FLEET_CONTROL"), "INVALID_ORDER_ACTION"),
        (lambda order: _with_wait(order, "waitForTrigger", "LOCAL"), "INVALID_ORDER_ACTION"),
    ],
)
def test_an_order_that_the_vehicle_cannot_do_is_refused(
    order: Order, change: Callable[[Order], Order], type_: str
) -> None:
    result = trip_of(change(order))

    assert isinstance(result, Refusal)
    assert result.type == type_


@pytest.mark.parametrize("payload", [b"{", b'{"orderId": 7}', b"\xff"])
def test_a_message_without_the_correct_form_is_refused(
    payload: bytes, vehicle: Vehicle, states: list[StateBody]
) -> None:
    refusal = read_order(payload)
    assert isinstance(refusal, Refusal)
    assert isinstance(read_instant_actions(payload), Refusal)

    vehicle.refuse_message(refusal)

    assert _message(states[-1])["errors"][0]["errorType"] == "VALIDATION_FAILURE"


@pytest.mark.parametrize("state", ["ONLINE", "OFFLINE", "CONNECTION_BROKEN"])
def test_the_connection_obeys_the_schema(state: ConnectionState) -> None:
    message = json.loads(encode(HEADER, ConnectionBody(connection_state=state)))

    _check("connection", message)
    assert message["timestamp"] == "1970-01-01T00:00:05.000Z"
