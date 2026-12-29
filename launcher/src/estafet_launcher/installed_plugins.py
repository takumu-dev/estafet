"""Finds the plugins of a factory that are in the plugin folder, and their simulated devices."""

import hashlib
from collections import Counter
from collections.abc import Iterable, Iterator
from pathlib import Path

from estafet_launcher.device_programs import DEVICES_FILE
from estafet_launcher.input_files import (
    Factory,
    FileProblems,
    SimulatedDevice,
    read_simulated_devices,
)


def _repeated(devices: Iterable[SimulatedDevice]) -> Iterator[str]:
    products = Counter((device.kind, device.vendor, device.model) for device in devices)
    for (kind, vendor, model), count in products.items():
        if count > 1:
            yield f"{DEVICES_FILE} has {count} images for the {kind} {vendor} {model}."


def _devices_of(
    folder: Path, plugin: str, api_folder: Path
) -> tuple[SimulatedDevice, ...] | FileProblems:
    path = folder / plugin / DEVICES_FILE
    if not path.exists():
        return ()
    devices = read_simulated_devices(path, api_folder)
    if isinstance(devices, FileProblems):
        problems = devices.problems
    else:
        problems = tuple(_repeated(devices.devices))
        if not problems:
            return devices.devices
    return FileProblems(tuple(f"The plugin {plugin}: {problem}" for problem in problems))


def installed_plugins(
    folder: Path, factory: Factory, api_folder: Path
) -> dict[str, tuple[SimulatedDevice, ...]] | FileProblems:
    """Return the simulated devices of each plugin that the factory uses from the folder.

    A plugin without the file has no simulated devices of its own.
    """
    names = sorted({device.plugin for _, device in factory.devices})
    found = {
        name: _devices_of(folder, name, api_folder) for name in names if (folder / name).is_dir()
    }
    problems = [
        problem
        for devices in found.values()
        if isinstance(devices, FileProblems)
        for problem in devices.problems
    ]
    if problems:
        return FileProblems(tuple(problems))
    return {
        name: devices for name, devices in found.items() if not isinstance(devices, FileProblems)
    }


def usable_plugins(folder: Path, api_folder: Path) -> dict[str, tuple[SimulatedDevice, ...]]:
    """Return the simulated devices of each plugin in the folder, without those with an error."""
    names = sorted(path.name for path in folder.glob("*") if path.is_dir())
    found = {name: _devices_of(folder, name, api_folder) for name in names}
    return {
        name: devices for name, devices in found.items() if not isinstance(devices, FileProblems)
    }


def checksums(folder: Path, plugins: Iterable[str]) -> str:
    """Return the checksum of each file of these plugins, in the form of the command sha256sum.

    A run saves them, because the version of the scheduler says nothing about these plugins.
    """
    files = (file for name in plugins for file in sorted((folder / name).rglob("*")))
    return "".join(
        f"{hashlib.sha256(file.read_bytes()).hexdigest()}  plugins/{file.relative_to(folder)}\n"
        for file in files
        if file.is_file()
    )
