"""Starts the program of one arm."""

import sys
from collections.abc import AsyncIterator
from contextlib import asynccontextmanager

import grpc
from estafet_api import arm_pb2_grpc
from estafet_common.arm.orders import Orders
from estafet_common.arm.program import ArmProgram, KnownNames, run_program

from estafet_ostrimek_t6.service import ArmService

# How long a connection can stay open after the last order, in seconds of real time.
_CLOSE_SECONDS = 1.0


@asynccontextmanager
async def _serve(address: str, orders: Orders, names: KnownNames) -> AsyncIterator[None]:
    server = grpc.aio.server()
    arm_pb2_grpc.add_ArmServicer_to_server(ArmService(orders, names.places), server)
    server.add_insecure_port(address)
    await server.start()
    yield
    await server.stop(_CLOSE_SECONDS)


_PROGRAM = ArmProgram(
    name="estafet-ostrimek-t6",
    description="An arm with a gRPC API. See api/arm-grpc/arm.proto.",
    address="0.0.0.0:50051",  # the port is open only in Docker
    serve=_serve,
    sends_reports=True,
)

if __name__ == "__main__":
    sys.exit(run_program(_PROGRAM))
