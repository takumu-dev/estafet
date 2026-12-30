"""The connection to the clock of the run. See api/clock/clock.proto.

Only the programs that use gRPC can import this module: it needs the extra "grpc" of the package.
"""

import asyncio
import logging
from collections.abc import Callable
from dataclasses import dataclass

import grpc
from estafet_api import clock_pb2, clock_pb2_grpc

from estafet_common.mailbox import Mailbox
from estafet_common.run_clock import RunClock

_LOG = logging.getLogger("clock")
# The time between two tries to connect, in seconds of real time.
_RETRY_SECONDS = 1.0


@dataclass(frozen=True, slots=True)
class OrderReports:
    """How many reports a device sent for an order."""

    number: int
    count: int


def open_channel(address: str) -> grpc.aio.Channel:
    """Open a connection that tries again each second.

    The library waits up to 2 minutes after some failures. The arm would then not know the time.
    """
    pause = int(_RETRY_SECONDS * 1000)
    options = [
        ("grpc.initial_reconnect_backoff_ms", pause),
        ("grpc.max_reconnect_backoff_ms", pause),
    ]
    return grpc.aio.insecure_channel(address, options=options)


async def follow_clock(
    channel: grpc.aio.Channel,
    program: str,
    clock: RunClock,
    take_new_reports: Callable[[], OrderReports | None] = lambda: None,
    mailbox: Mailbox | None = None,
) -> None:
    """Move the clock with the time of the run. Connect again when the connection stops.

    The clock of the calculated world stands still until this program confirms the time. The program
    does this when it has all messages of other programs, and when no work holds its own clock.
    """
    mailbox = mailbox or Mailbox()
    stub = clock_pb2_grpc.ClockStub(channel)
    # What the world must know. After a lost connection, the world asks for the same time again.
    confirmation = clock_pb2.Confirmation()
    while True:
        try:
            call = stub.Follow(wait_for_ready=True)
            await call.write(clock_pb2.FollowRequest(join=clock_pb2.Join(program=program)))
            message = await call.read()
            while isinstance(message, clock_pb2.FollowResponse):
                clock.advance_to(message.time)
                if message.must_confirm:
                    await mailbox.wait_until_received(
                        {entry.program: entry.count for entry in message.messages}
                    )
                    await clock.wait_until_idle()
                    confirmation.worked |= clock.take_worked()
                    if (reports := take_new_reports()) is not None:
                        confirmation.reports.add(order=reports.number, count=reports.count)
                    del confirmation.messages[:]
                    for name, count in mailbox.sent.items():
                        confirmation.messages.add(program=name, count=count)
                    await call.write(clock_pb2.FollowRequest(confirmation=confirmation))
                message = await call.read()
                if isinstance(message, clock_pb2.FollowResponse):
                    # The world continues, so it has the confirmation.
                    confirmation = clock_pb2.Confirmation()
        except grpc.aio.AioRpcError as error:
            _LOG.warning("No connection to the clock: %s", error.details())
        except asyncio.InvalidStateError:
            # The library says this when the connection stopped before the program could confirm.
            _LOG.warning("The connection to the clock stopped during the work of the program.")
        await asyncio.sleep(_RETRY_SECONDS)
