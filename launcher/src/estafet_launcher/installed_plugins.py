"""Finds the plugins of a factory that are in the plugin folder, and their simulated devices."""

import hashlib
from collections import Counter
from collections.abc import Iterable, Iterator
from pathlib import Path

from estafet_launcher.device_programs import DEVICES_FILE, SimulatedDevice
from estafet_launcher.input_files import Factory, FileProblems, read_simulated_devices


def _plugin_names(factory: Factory) -> Iterator[str]:
    for area in factory.areas.values():
        yield area.arm.plugin
        yield from (machine.plugin for machine in area.machines)
        if area.storage is not None:
            yield area.storage.robot.plugin
    if factory.fleet_manager is not None:
        yield factory.fleet_manager.plugin


def _repeated(devices: Iterable[SimulatedDevice]) -> Iterator[str]:
    products = Counter((device.kind, device.vendor, device.model) for device in devices)
    for (kind, vendor, model), count in products.items():
        if count > 1:
            yield f"{DEVICES_FILE} has {count} images for the {kind} {vendor} {model}."


def installed_plugins(
    folder: Path, factory: Factory, api_folder: Path
) -> dict[str, tuple[SimulatedDevice, ...]] | FileProblems:
    """Return the simulated devices of each plugin that the factory uses from the folder.

    A plugin without the file has no simulated devices of its own.
    """
    plugins: dict[str, tuple[SimulatedDevice, ...]] = {}
    problems: list[str] = []
    for name in sorted(set(_plugin_names(factory))):
        if not (folder / name).is_dir():
            continue
        path = folder / name / DEVICES_FILE
        if not path.exists():
            plugins[name] = ()
            continue
        devices = read_simulated_devices(path, api_folder)
        if isinstance(devices, FileProblems):
            found = list(devices.problems)
        else:
            plugins[name] = devices.devices
            found = list(_repeated(devices.devices))
        problems += (f"The plugin {name}: {problem}" for problem in found)
    return FileProblems(tuple(problems)) if problems else plugins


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
