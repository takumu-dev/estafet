"""Which program simulates each device. The vendor and the model select it, not the plugin."""

from collections.abc import Iterable, Iterator, Mapping, Sequence
from dataclasses import dataclass
from typing import Literal

from estafet_launcher.input_files import Device, DeviceKind, Factory, SimulatedDevice
from estafet_launcher.problems import FactoryProblem

DEVICES_FILE = "simulated-devices.yaml"
"""The file in the folder of a plugin that names the images of its simulated devices."""


@dataclass(frozen=True, slots=True)
class Product:
    """A product that people can put into a factory, with all that the factory file needs."""

    kind: DeviceKind | Literal["vehicle"]
    vendor: str
    model: str
    plugin: str | None = None
    type: str | None = None
    address: str | None = None


VEHICLE = Product("vehicle", "Trolvanti", "V1")
"""The only vehicle with a 3D model and a program. It has no plugin, because only the fleet manager
speaks to it."""


def standard_image(program: str) -> str:
    """Return the image of a program in this repository. The start command builds it."""
    return f"estafet-{program}:${{ESTAFET_TAG:?}}"


# The devices of this repository, by the name of their plugin. The programs have the names of their
# APIs. One vendor can have products with different APIs, and then it has more than one program.
_STANDARD_DEVICES = {
    "brontavel": SimulatedDevice(
        "arm", "Brontavel", "B6", standard_image("arm-ros2"), address="/{ros_name}"
    ),
    "grumholt": SimulatedDevice(
        "arm", "Grumholt", "300", standard_image("arm-text"), address="tcp://{name}:4001"
    ),
    "ostrimek": SimulatedDevice(
        "arm", "Ostrimek", "T6", standard_image("arm-grpc"), address="http://{name}:50051"
    ),
    "frasmark": SimulatedDevice(
        "machine",
        "Frasmark",
        "M5",
        standard_image("cnc-opcua"),
        type="cnc",
        address="opc.tcp://{name}:4840",
    ),
    "okulavo": SimulatedDevice(
        "machine",
        "Okulavo",
        "S2",
        standard_image("inspection"),
        type="inspection",
        address="http://{name}:8080",
    ),
    "spulvana": SimulatedDevice(
        "machine",
        "Spulvana",
        "W2",
        standard_image("wash-modbus"),
        type="wash",
        address="tcp://{name}:502",
    ),
    "stavrack": SimulatedDevice(
        "storage robot",
        "Stavrack",
        "H20",
        standard_image("storage-soap"),
        address="http://{name}:8080",
    ),
    "trolvanti": SimulatedDevice(
        "fleet manager",
        "Trolvanti",
        "Fleet",
        standard_image("fleet"),
        address="http://{name}:8080",
    ),
}


type _Images = Mapping[tuple[DeviceKind, str, str], str]


def _images(devices: Iterable[SimulatedDevice]) -> _Images:
    return {(device.kind, device.vendor, device.model): device.image for device in devices}


def _products(plugin: str, devices: Iterable[SimulatedDevice]) -> Iterator[Product]:
    for device in devices:
        # Without its type or its address, people must write the device into the file themselves.
        if device.address is not None and (device.type is not None or device.kind != "machine"):
            yield Product(
                device.kind, device.vendor, device.model, plugin, device.type, device.address
            )


class DevicePrograms:
    """The programs of this repository, and those of the plugins in the plugin folder."""

    def __init__(self, installed: Mapping[str, Sequence[SimulatedDevice]]) -> None:
        """Use the devices of each installed plugin, by the name of the plugin.

        A plugin can also be for a device of this repository, and then it needs no image.
        """
        self._standard = _images(_STANDARD_DEVICES.values())
        self._installed = {
            plugin: {**self._standard, **_images(devices)} for plugin, devices in installed.items()
        }
        self.products: tuple[Product, ...] = (
            *(
                product
                for plugin, device in _STANDARD_DEVICES.items()
                for product in _products(plugin, [device])
            ),
            VEHICLE,
            *(
                product
                for plugin, devices in installed.items()
                for product in _products(plugin, devices)
            ),
        )

    def _image(self, kind: DeviceKind, device: Device) -> str | None:
        images = self._installed.get(device.plugin, self._standard)
        return images.get((kind, device.vendor, device.model))

    def has_plugin(self, kind: DeviceKind, name: str) -> bool:
        """Tell if a plugin is in the plugin folder, or in this repository for this kind."""
        standard = _STANDARD_DEVICES.get(name)
        return name in self._installed or (standard is not None and standard.kind == kind)

    def missing(self, factory: Factory) -> Iterator[FactoryProblem]:
        """Return the devices that the start command cannot simulate."""
        for kind, device in factory.devices:
            if self._image(kind, device) is None:
                yield FactoryProblem(
                    f"{device.name}: The start command has no simulated {kind} "
                    f"{device.vendor} {device.model}.{self._help(device)}",
                    (device.name,),
                )

    def _help(self, device: Device) -> str:
        if device.plugin in self._installed:
            return f" Write its Docker image in plugins/{device.plugin}/{DEVICES_FILE}."
        if device.vendor not in {vendor for _, vendor, _ in self._standard}:
            return f" The devices of a different vendor need a plugin in plugins/{device.plugin}/."
        return ""

    def images(self, factory: Factory) -> dict[str, str]:
        """Return the image of each device by the name of the device."""
        images = ((device.name, self._image(kind, device)) for kind, device in factory.devices)
        return {name: image for name, image in images if image is not None}
