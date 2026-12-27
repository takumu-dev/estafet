"""The gRPC service of the arm. See api/arm-grpc/arm.proto."""

from collections.abc import AsyncIterator, Collection

import grpc
from estafet_api import arm_pb2, arm_pb2_grpc
from estafet_common.arm.orders import Busy, MoveOrder, MoveReport, Orders, Phase, State, Stopping

_STATES = {
    State.ACCEPTED: arm_pb2.ORDER_STATE_ACCEPTED,
    State.RUNNING: arm_pb2.ORDER_STATE_RUNNING,
    State.DONE: arm_pb2.ORDER_STATE_DONE,
    State.FAILED: arm_pb2.ORDER_STATE_FAILED,
}
_PHASES = {
    Phase.NONE: arm_pb2.PHASE_UNSPECIFIED,
    Phase.PICK: arm_pb2.PHASE_PICK,
    Phase.CARRY: arm_pb2.PHASE_CARRY,
    Phase.PLACE: arm_pb2.PHASE_PLACE,
    Phase.RETURN: arm_pb2.PHASE_RETURN,
}


def _message(report: MoveReport) -> arm_pb2.MoveState:
    return arm_pb2.MoveState(
        order=report.number,
        state=_STATES[report.state],
        phase=_PHASES[report.phase],
        picks=report.picks,
        failure="" if report.failure is None else report.failure.reason,
        accepted_at=report.accepted_at,
        ended_at=report.ended_at,
    )


class ArmService(arm_pb2_grpc.ArmServicer):
    """The API of the arm for the scheduler."""

    def __init__(self, orders: Orders, places: Collection[str]) -> None:
        """Accept orders between these places."""
        self._orders = orders
        self._places = places

    async def MovePart(
        self,
        request: arm_pb2.MovePartRequest,
        context: grpc.aio.ServicerContext[arm_pb2.MovePartRequest, arm_pb2.MoveState],
    ) -> AsyncIterator[arm_pb2.MoveState]:
        """Start an order, and send its states."""
        # "from" is a word of the Python language, so the field has no attribute.
        order = MoveOrder(request.order, request.part, getattr(request, "from"), request.to)
        if order.number <= 0:
            await context.abort(
                grpc.StatusCode.INVALID_ARGUMENT, "The order number is not positive."
            )
        for place in (order.origin, order.target):
            if place not in self._places:
                await context.abort(
                    grpc.StatusCode.INVALID_ARGUMENT, f"The place {place!r} is unknown."
                )
        reports = self._orders.submit(order)
        if isinstance(reports, Busy):
            await context.abort(
                grpc.StatusCode.FAILED_PRECONDITION,
                f"The arm is busy with the order {reports.active_number}.",
            )
        if isinstance(reports, Stopping):
            await context.abort(grpc.StatusCode.UNAVAILABLE, "The arm program stops.")
        async for report in reports:
            yield _message(report)

    async def GetMove(
        self,
        request: arm_pb2.GetMoveRequest,
        context: grpc.aio.ServicerContext[arm_pb2.GetMoveRequest, arm_pb2.MoveState],
    ) -> arm_pb2.MoveState:
        """Return the last state of an order."""
        report = self._orders.report(request.order)
        if report is None:
            await context.abort(grpc.StatusCode.NOT_FOUND, f"The order {request.order} is unknown.")
        return _message(report)
