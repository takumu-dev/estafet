"""Which program simulates each device. The vendor and the model select it, not the plugin."""

from collections.abc import Iterator, Mapping
from types import MappingProxyType
from typing import Protocol

from estafet_common.run_file import RunFile


class _Device(Protocol):
    @property
    def name(self) -> str: ...
    @property
    def vendor(self) -> str: ...
    @property
    def model(self) -> str: ...


type _Programs = Mapping[tuple[str, str], str]

# The programs have the names of their APIs. One vendor can have products with different APIs, and
# then it has more than one program.
_ARMS: _Programs = MappingProxyType(
    {
        ("Brontavel", "B6"): "arm-ros2",
        ("Grumholt", "300"): "arm-text",
        ("Ostrimek", "T6"): "arm-grpc",
    }
)
_MACHINES: _Programs = MappingProxyType(
    {
        ("Frasmark", "M5"): "cnc-opcua",
        ("Okulavo", "S2"): "inspection",
        ("Spulvana", "W2"): "wash-modbus",
    }
)
_STORAGE_ROBOTS: _Programs = MappingProxyType({("Stavrack", "H20"): "storage-soap"})
_FLEET_MANAGERS: _Programs = MappingProxyType({("Trolvanti", "Fleet"): "fleet"})


def _devices(run: RunFile) -> Iterator[tuple[str, _Device, _Programs]]:
    """Return each device with the name of its kind and the programs for this kind."""
    yield from (("arm", arm, _ARMS) for arm in run.arms)
    yield from (("machine", machine, _MACHINES) for machine in run.machines)
    yield from (("storage robot", robot, _STORAGE_ROBOTS) for robot in run.storage_robots)
    if run.fleet is not None:
        yield "fleet manager", run.fleet.manager, _FLEET_MANAGERS


def devices_without_program(run: RunFile) -> Iterator[str]:
    """Return one sentence for each device that the start command cannot simulate."""
    for kind, device, programs in _devices(run):
        if (device.vendor, device.model) not in programs:
            yield (
                f"{device.name}: The start command has no simulated {kind} "
                f"{device.vendor} {device.model}."
            )


def device_programs(run: RunFile) -> dict[str, str]:
    """Return the program of each device by the name of the device. Each device must have one."""
    return {
        device.name: programs[device.vendor, device.model] for _, device, programs in _devices(run)
    }
