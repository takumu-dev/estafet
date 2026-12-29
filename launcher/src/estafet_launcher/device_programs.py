"""Which program simulates each device. The vendor and the model select it, not the plugin."""

from collections.abc import Iterable, Iterator, Mapping
from dataclasses import dataclass
from typing import Literal, Protocol

from estafet_common.run_file import RunFile

DEVICES_FILE = "simulated-devices.yaml"
"""The file in the folder of a plugin that names the images of its simulated devices."""

type DeviceKind = Literal["arm", "machine", "storage robot", "fleet manager"]


class _Device(Protocol):
    @property
    def name(self) -> str: ...
    @property
    def plugin(self) -> str: ...
    @property
    def vendor(self) -> str: ...
    @property
    def model(self) -> str: ...


@dataclass(frozen=True, slots=True)
class SimulatedDevice:
    """The Docker image that simulates one product."""

    kind: DeviceKind
    vendor: str
    model: str
    image: str


def _standard(kind: DeviceKind, vendor: str, model: str, program: str) -> SimulatedDevice:
    return SimulatedDevice(kind, vendor, model, standard_image(program))


def standard_image(program: str) -> str:
    """Return the image of a program in this repository. The start command builds it."""
    return f"estafet-{program}:${{ESTAFET_TAG:?}}"


# The programs have the names of their APIs. One vendor can have products with different APIs, and
# then it has more than one program.
_STANDARD_DEVICES = (
    _standard("arm", "Brontavel", "B6", "arm-ros2"),
    _standard("arm", "Grumholt", "300", "arm-text"),
    _standard("arm", "Ostrimek", "T6", "arm-grpc"),
    _standard("machine", "Frasmark", "M5", "cnc-opcua"),
    _standard("machine", "Okulavo", "S2", "inspection"),
    _standard("machine", "Spulvana", "W2", "wash-modbus"),
    _standard("storage robot", "Stavrack", "H20", "storage-soap"),
    _standard("fleet manager", "Trolvanti", "Fleet", "fleet"),
)


def _devices(run: RunFile) -> Iterator[tuple[DeviceKind, _Device]]:
    yield from (("arm", arm) for arm in run.arms)
    yield from (("machine", machine) for machine in run.machines)
    yield from (("storage robot", robot) for robot in run.storage_robots)
    if run.fleet is not None:
        yield "fleet manager", run.fleet.manager


type _Images = Mapping[tuple[DeviceKind, str, str], str]


def _images(devices: Iterable[SimulatedDevice]) -> _Images:
    return {(device.kind, device.vendor, device.model): device.image for device in devices}


class DevicePrograms:
    """The programs of this repository, and those of the plugins in the plugin folder."""

    def __init__(self, installed: Mapping[str, Iterable[SimulatedDevice]]) -> None:
        """Use the devices of each installed plugin, by the name of the plugin.

        A plugin can also be for a device of this repository, and then it needs no image.
        """
        self._standard = _images(_STANDARD_DEVICES)
        self._installed = {
            plugin: {**self._standard, **_images(devices)} for plugin, devices in installed.items()
        }

    def _image(self, kind: DeviceKind, device: _Device) -> str | None:
        images = self._installed.get(device.plugin, self._standard)
        return images.get((kind, device.vendor, device.model))

    def missing(self, run: RunFile) -> Iterator[str]:
        """Return one sentence for each device that the start command cannot simulate."""
        for kind, device in _devices(run):
            if self._image(kind, device) is None:
                yield (
                    f"{device.name}: The start command has no simulated {kind} "
                    f"{device.vendor} {device.model}.{self._help(device)}"
                )

    def _help(self, device: _Device) -> str:
        if device.plugin in self._installed:
            return f" Write its Docker image in plugins/{device.plugin}/{DEVICES_FILE}."
        if device.vendor not in {vendor for _, vendor, _ in self._standard}:
            return f" The devices of a different vendor need a plugin in plugins/{device.plugin}/."
        return ""

    def images(self, run: RunFile) -> dict[str, str]:
        """Return the image of each device by the name of the device."""
        images = ((device.name, self._image(kind, device)) for kind, device in _devices(run))
        return {name: image for name, image in images if image is not None}
