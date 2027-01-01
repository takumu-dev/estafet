"""Writes the Docker Compose file that starts one program for each device."""

from collections.abc import Mapping

import yaml
from estafet_common.program import READY_FILE
from estafet_common.run_file import Fleet, RunFile

from estafet_launcher.device_programs import standard_image

type _Service = dict[str, object]

# In the containers, the run file is always here.
_RUN_FILE_VOLUME = "./run.json:/run/estafet/run.json:ro"
# Only the world reads this file. The other programs get to know a problem when it occurs.
_PROBLEMS_FILE_VOLUME = "./problems.json:/run/estafet/problems.json:ro"
_BROKER = "vehicle-broker"
_WEB_PROXY = "web-proxy"
_WORLD_NETWORKS = {
    "devices": {"aliases": ["world-clock"]},
    "link": {"aliases": ["world-link"]},
    "problems": {"aliases": ["world-problems"]},
}
# The user of the computer, so that the saved runs belong to this user.
_USER = "${ESTAFET_USER:?}"
# All programs of a run can be in one control group, so that Linux measures them together. Without a
# name, Docker selects the group.
_CONTROL_GROUP = "${ESTAFET_CONTROL_GROUP:-}"

# Each program makes this file when it is ready.
_READY_CHECK = {
    "test": ["CMD", "test", "-e", str(READY_FILE)],
    "interval": "30s",
    "start_period": "120s",
    "start_interval": "0.5s",
}
# Docker stops the programs in the opposite sequence: first the scheduler, so that it can wait for
# its orders, then the devices, and then the world. A device also waits for its active order.
_STOP_TIME = "40s"


def _after(*services: str) -> dict[str, object]:
    return {name: {"condition": "service_started"} for name in services}


def _service(image: str, networks: object, *, command: list[str] | None = None) -> _Service:
    service: _Service = {
        "image": image,
        # The start command says which image is missing. It never downloads one.
        "pull_policy": "never",
        "user": _USER,
        "cgroup_parent": _CONTROL_GROUP,
        "networks": networks,
        "volumes": [_RUN_FILE_VOLUME],
        "read_only": True,
        "cap_drop": ["ALL"],
        "security_opt": ["no-new-privileges"],
        "tmpfs": ["/tmp"],  # noqa: S108 - a private folder in the container
        "init": True,
        "healthcheck": _READY_CHECK,
    }
    if command is not None:
        service["command"] = command
    return service


def _calculated_world() -> _Service:
    """Return the world without 3D. It needs no graphics processor."""
    service = _service(standard_image("world-fast"), _WORLD_NETWORKS, command=["calculate"])
    service["volumes"] = [_RUN_FILE_VOLUME, _PROBLEMS_FILE_VOLUME]
    return service


def _world(speed: float) -> _Service:
    command = ["simulate", "--speed", f"{speed:g}"]
    service = _service(standard_image("world"), _WORLD_NETWORKS, command=command)
    service["volumes"] = [
        _RUN_FILE_VOLUME,
        _PROBLEMS_FILE_VOLUME,
        "./world.sdf:/run/estafet/world.sdf:ro",
    ]
    service["devices"] = ["/dev/dri"]
    service["group_add"] = ["${ESTAFET_GRAPHICS_GROUP:?}"]
    return service


def _window() -> _Service:
    """Return the Gazebo window. It is in the network of the world, where Gazebo sends its data."""
    service = _service(standard_image("world"), None, command=["window"])
    del service["networks"]
    service["network_mode"] = "service:world"
    service["profiles"] = ["window"]
    service["depends_on"] = {"world": {"condition": "service_healthy"}}
    del service["healthcheck"]
    service["environment"] = {"DISPLAY": "${DISPLAY:-}", "XAUTHORITY": "/run/estafet/xauthority"}
    service["volumes"] = [
        "./window.config:/run/estafet/window.config:ro",
        "/tmp/.X11-unix:/tmp/.X11-unix:ro",  # noqa: S108 - the fixed folder of the display server
        "${XAUTHORITY:-/dev/null}:/run/estafet/xauthority:ro",
    ]
    service["devices"] = ["/dev/dri"]
    service["group_add"] = ["${ESTAFET_GRAPHICS_GROUP:?}"]
    return service


def _device(image: str, *command: str) -> _Service:
    service = _service(image, ["devices", "link"], command=[*command])
    service["depends_on"] = _after("world")
    service["stop_grace_period"] = _STOP_TIME
    return service


def _vehicle_broker() -> _Service:
    """Return the program that gives the messages of the fleet manager to the vehicles."""
    service = _service(standard_image(_BROKER), ["vehicles"])
    # The image has no program that makes the ready file. The other programs connect again.
    del service["healthcheck"]
    service["volumes"] = []
    # Without these folders, Docker makes a volume for each run, and does not delete it.
    service["tmpfs"] = ["/mosquitto/data", "/mosquitto/log"]
    return service


def _vehicle(name: str, *options: str) -> _Service:
    service = _device(standard_image("trolvanti-v1"), name, *options)
    service["networks"] = ["devices", "link", "vehicles"]
    service["depends_on"] = _after("world", _BROKER)
    return service


def _fleet_manager(image: str, fleet: Fleet) -> _Service:
    # Not on the network "link": the fleet manager knows only what the vehicles tell it.
    service = _device(image, fleet.manager.name)
    service["networks"] = ["devices", "vehicles"]
    # The fleet manager stops first, so that the vehicles can end their transports.
    service["depends_on"] = _after("world", _BROKER, *(item.name for item in fleet.vehicles))
    return service


def _fleet(images: Mapping[str, str], fleet: Fleet | None, *options: str) -> dict[str, _Service]:
    if fleet is None:
        return {}
    vehicles = {vehicle.name: _vehicle(vehicle.name, *options) for vehicle in fleet.vehicles}
    return {
        _BROKER: _vehicle_broker(),
        **vehicles,
        fleet.manager.name: _fleet_manager(images[fleet.manager.name], fleet),
    }


def _web_proxy() -> _Service:
    """Return the web server for the browser. Only it can send a problem to the world."""
    service = _service(standard_image(_WEB_PROXY), ["devices", "problems"])
    # The image has no program that makes the ready file.
    del service["healthcheck"]
    service["volumes"] = []
    service["ports"] = ["127.0.0.1:${ESTAFET_PORT:?}:8080"]
    return service


def _scheduler(devices: list[str]) -> _Service:
    # Not on the network "link": the scheduler uses only the APIs of the devices and the clock. Also
    # not on the network "problems": only the devices can tell it that a step is late.
    service = _service(standard_image("scheduler"), ["devices"])
    service["volumes"] = [
        _RUN_FILE_VOLUME,
        "${ESTAFET_PLUGINS:?}:/opt/estafet-plugins:ro",
        "${ESTAFET_HISTORY:?}:/var/lib/estafet",
        "${ESTAFET_NUMBERS:?}:/var/lib/estafet-numbers",
    ]
    service["environment"] = {
        "OrderNumbers": "/var/lib/estafet-numbers/last",
        "StopAtEnd": "${ESTAFET_STOP_AT_END:?}",
    }
    # The page shows the run until the scheduler stops, so the web server stops after it.
    service["depends_on"] = _after("world", _WEB_PROXY, *devices)
    service["stop_grace_period"] = _STOP_TIME
    return service


def compose_file(run: RunFile, images: Mapping[str, str], speed: float | None) -> str:
    """Return the text of the Compose file for a run.

    The images are those of the devices, by the name of the device. A fast run has no 3D world and
    no window, and thus no speed.
    """
    if speed is None:
        world, moves = {"world": _calculated_world()}, ["--planned-moves"]
    else:
        world, moves = {"world": _world(speed), "window": _window()}, []
    devices = {arm.name: _device(images[arm.name], arm.name, *moves) for arm in run.arms}
    devices |= {
        machine.name: _device(images[machine.name], machine.name) for machine in run.machines
    }
    devices |= {
        robot.name: _device(images[robot.name], robot.name, *moves) for robot in run.storage_robots
    }
    devices |= _fleet(images, run.fleet, *moves)
    services = {
        **world,
        **devices,
        _WEB_PROXY: _web_proxy(),
        "scheduler": _scheduler(list(devices)),
    }
    # Docker connects an internal network only to the containers on it.
    internal = {"internal": True}
    networks = {
        "devices": {},
        "link": internal.copy(),
        "vehicles": internal.copy(),
        "problems": internal.copy(),
    }
    content = {"name": "estafet", "services": services, "networks": networks}
    return "# The start command makes this file again at each start.\n" + yaml.safe_dump(
        content, sort_keys=False
    )
