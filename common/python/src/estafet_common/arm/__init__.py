"""What all arms in Python share: the orders and the movements, but not the API for the scheduler.

Only the programs that use gRPC can import this package, because the world program speaks gRPC. It
needs the extra "grpc" of `estafet-common`.
"""
