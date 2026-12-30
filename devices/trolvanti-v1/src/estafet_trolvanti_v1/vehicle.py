"""The orders of a vehicle. See api/vda5050/README.md."""

import asyncio
import logging
from collections.abc import Callable
from enum import Enum, auto
from typing import Protocol

from estafet_common.run_clock import ClockHold, RunClock

from estafet_trolvanti_v1.drivers import OnPoint
from estafet_trolvanti_v1.messages import (
    Action,
    ActionState,
    ActionStatus,
    EdgeState,
    Error,
    ErrorReference,
    InstantActions,
    Load,
    NodeState,
    Order,
    Refusal,
    RobotPosition,
    StateBody,
)
from estafet_trolvanti_v1.orders import trip_of
from estafet_trolvanti_v1.trip import DriveFailure, Pose, Trip

_LOG = logging.getLogger("vehicle")
# The vehicle is at the first node of an order when it is nearer than this, in metres.
_START_TOLERANCE = 0.05


class Driver(Protocol):
    """Moves the vehicle."""

    @property
    def pose(self) -> Pose:
        """The last known position."""

    async def drive(
        self, trip: Trip, load: str | None, hold: ClockHold, on_point: OnPoint
    ) -> DriveFailure | None:
        """Drive to the end of a trip. Call `on_point` at each point after the first one."""


class Tray(Protocol):
    """The sensor of the tray. It operates only in a dock."""

    async def part_in(self, dock: str) -> str | DriveFailure | None:
        """Return the name of the part on the tray, or None when the tray is empty."""


class _Phase(Enum):
    IDLE = auto()
    DRIVING = auto()
    WAITING = auto()
    BROKEN = auto()


_WAIT_STATUS: dict[_Phase, ActionStatus] = {
    _Phase.IDLE: "FINISHED",
    _Phase.DRIVING: "WAITING",
    _Phase.WAITING: "RUNNING",
    _Phase.BROKEN: "FAILED",
}


class Vehicle:
    """Does one order at a time, and gives its state after each change."""

    def __init__(
        self,
        clock: RunClock,
        driver: Driver,
        tray: Tray,
        dock: str,
        send_state: Callable[[StateBody], None],
    ) -> None:
        """Stand in a dock without an order."""
        self._clock = clock
        self._driver = driver
        self._tray = tray
        self._first_dock = dock
        self._send_state = send_state
        self._phase = _Phase.IDLE
        self._trip: Trip | None = None
        # The number of the last point of the trip where the vehicle was.
        self._passed = 0
        self._load: str | None = None
        self._instant_actions: dict[str, ActionState] = {}
        self._errors: tuple[Error, ...] = ()
        self._task: asyncio.Task[None] | None = None

    def take_order(self, order: Order) -> None:
        """Start an order. The same order again changes nothing."""
        if self._trip is None or order.order_id != self._trip.order:
            trip = trip_of(order)
            refusal = trip if isinstance(trip, Refusal) else self._refusal(trip)
            if refusal is not None:
                self._refuse(refusal, "orderId", order.order_id)
            elif isinstance(trip, Trip):
                self._start(trip)
        self.report()

    async def take_actions(self, actions: InstantActions) -> None:
        """Do the actions that cannot wait. A known action does not start again."""
        for action in actions.actions:
            if action.action_id not in self._instant_actions:
                await self._do(action)
        self.report()

    def refuse_message(self, refusal: Refusal) -> None:
        """Say that a message has no correct form."""
        self._refuse(refusal)
        self.report()

    def report(self) -> None:
        """Send the present state."""
        self._send_state(self._state())

    async def stop(self, seconds: float) -> None:
        """Wait until the vehicle stands still. After this real time, it stops on the road."""
        if self._task is not None:
            await asyncio.wait([self._task], timeout=seconds)
            self._task.cancel()
            await asyncio.wait([self._task])

    def _refusal(self, trip: Trip) -> Refusal | None:
        """Return why the vehicle cannot do a trip now."""
        if self._phase is not _Phase.IDLE:
            return Refusal("OTHER_ORDER_ACTIVE", "The vehicle did not end its last order.")
        if self._driver.pose.distance_to(trip.start.x, trip.start.y) > _START_TOLERANCE:
            return Refusal("START_NODE_OUT_OF_RANGE", "The vehicle is not at the first node.")
        return None

    def _start(self, trip: Trip) -> None:
        self._trip = trip
        self._passed = 0
        self._errors = ()
        self._phase = _Phase.DRIVING
        # The task gets the hold here, so that the clock does not move before the task starts.
        self._task = asyncio.create_task(self._run(trip, self._clock.hold()))

    async def _run(self, trip: Trip, hold: ClockHold) -> None:
        _LOG.info("Drives to the dock %s for the order %s.", trip.dock, trip.order)
        failure: DriveFailure | None = DriveFailure("The vehicle program has an error.")
        with hold:
            try:
                failure = await self._driver.drive(trip, self._load, hold, self._pass_point)
                if failure is None:
                    failure = await self._look_at_tray(trip.dock)
            except asyncio.CancelledError:
                failure = DriveFailure("The vehicle program stopped.")
            finally:
                if failure is None:
                    self._phase = _Phase.WAITING
                else:
                    self._break(failure)
                self.report()

    def _pass_point(self, number: int) -> None:
        self._passed = number
        # At the last point, the vehicle first looks at its tray.
        if self._trip is not None and number < len(self._trip.legs):
            self.report()

    async def _look_at_tray(self, dock: str) -> DriveFailure | None:
        part = await self._tray.part_in(dock)
        if isinstance(part, DriveFailure):
            return part
        self._load = part
        return None

    async def _do(self, action: Action) -> None:
        failure: DriveFailure | None = None
        if action.action_type == "trigger" and self._phase is _Phase.WAITING and self._trip:
            failure = await self._look_at_tray(self._trip.dock)
            self._phase = _Phase.IDLE
        elif action.action_type == "stateRequest":
            if self._trip is None:
                failure = await self._look_at_tray(self._first_dock)
        else:
            reason = f"The vehicle cannot do the action {action.action_type} now."
            self._refuse(Refusal("INVALID_INSTANT_ACTION", reason), "actionId", action.action_id)
            return
        if failure is not None:
            self._break(failure)
        self._instant_actions[action.action_id] = ActionState(
            action_id=action.action_id, action_type=action.action_type, action_status="FINISHED"
        )

    def _break(self, failure: DriveFailure) -> None:
        """Stand still until people look at the vehicle."""
        _LOG.error("%s", failure.reason)
        self._phase = _Phase.BROKEN
        error = Error(
            error_type="DRIVE_FAILURE", error_level="FATAL", error_description=failure.reason
        )
        self._errors = (*self._errors, error)

    def _refuse(self, refusal: Refusal, key: str = "", value: str = "") -> None:
        _LOG.warning("%s", refusal.reason)
        error = Error(
            error_type=refusal.type,
            error_level="WARNING",
            error_description=refusal.reason,
            error_references=(ErrorReference(reference_key=key, reference_value=value),)
            if key
            else (),
        )
        if error not in self._errors:
            self._errors = (*self._errors, error)

    def _state(self) -> StateBody:
        trip, passed, pose = self._trip, self._passed, self._driver.pose
        legs = list(enumerate(trip.legs, 1))[passed:] if trip else []
        return StateBody(
            order_id=trip.order if trip else "",
            order_update_id=0,
            last_node_id=trip.points[passed].name if trip else self._first_dock,
            last_node_sequence_id=2 * passed,
            node_states=tuple(
                NodeState(node_id=leg.end.name, sequence_id=2 * number) for number, leg in legs
            ),
            edge_states=tuple(
                EdgeState(edge_id=leg.name, sequence_id=2 * number - 1) for number, leg in legs
            ),
            driving=self._phase is _Phase.DRIVING,
            mobile_robot_position=RobotPosition(x=pose.x, y=pose.y, theta=pose.turn),
            loads=(Load(load_id=self._load),) if self._load else (),
            action_states=(
                ActionState(
                    action_id=trip.wait,
                    action_type="waitForTrigger",
                    action_status=_WAIT_STATUS[self._phase],
                ),
            )
            if trip
            else (),
            instant_action_states=tuple(self._instant_actions.values()),
            errors=self._errors,
        )
