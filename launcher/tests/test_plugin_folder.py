"""A plugin in the plugin folder brings the names of its simulated devices."""

import hashlib
import json
import shutil
from pathlib import Path
from typing import Any

import pytest
import yaml
from estafet_launcher.__main__ import main
from jsonschema import Draft202012Validator

ROOT = Path(__file__).parents[2]
DEVICES = """
devices:
  - { kind: machine, vendor: Acme Robotics, model: Eye 1, image: "acme-eye:1.0" }
  - { kind: arm, vendor: Acme Robotics, model: Arm 1, image: registry.example/acme-arm }
"""


@pytest.fixture
def root(tmp_path: Path) -> Path:
    """Make a factory with a machine and an arm of a plugin in the plugin folder."""
    for folder in ("api", "factories", "products", "scenarios"):
        shutil.copytree(ROOT / folder, tmp_path / folder)
    factory = tmp_path / "factories/small.yaml"
    data = yaml.safe_load(factory.read_text(encoding="utf-8"))
    area = data["areas"]["inspection"]
    acme = {"vendor": "Acme Robotics", "plugin": "acme-robotics"}
    area["arm"] |= acme | {"model": "Arm 1"}
    area["machines"][0] |= acme | {"model": "Eye 1"}
    factory.write_text(yaml.safe_dump(data), encoding="utf-8")
    _install(tmp_path, "acme-robotics", DEVICES)
    return tmp_path


def _install(root: Path, plugin: str, devices: str) -> None:
    folder = root / "plugins" / plugin
    folder.mkdir(parents=True, exist_ok=True)
    (folder / "simulated-devices.yaml").write_text(devices, encoding="utf-8")


def _launch(root: Path, *more: str) -> int:
    arguments = ["one-part", f"--root={root}", f"--output={root}/run", "--run=r", "--version=0"]
    return main([*arguments, *more])


def _services(root: Path) -> dict[str, Any]:
    services: dict[str, Any] = yaml.safe_load(
        (root / "run/compose.yaml").read_text(encoding="utf-8")
    )["services"]
    return services


@pytest.mark.parametrize("mode", [["--fast"], []], ids=["fast", "3D"])
def test_the_image_of_the_plugin_starts_like_a_standard_program(
    root: Path, mode: list[str]
) -> None:
    assert _launch(root, *mode) == 0

    services = _services(root)
    assert services["arm-2"]["image"] == "registry.example/acme-arm"
    assert services["inspection-1"]["image"] == "acme-eye:1.0"
    for own, standard in (("arm-2", "arm-1"), ("inspection-1", "cnc-1")):
        assert services[own] == services[standard] | {
            "image": services[own]["image"],
            "command": [own, *services[standard]["command"][1:]],
        }


def test_docker_never_downloads_an_image(root: Path) -> None:
    assert _launch(root) == 0

    assert {service["pull_policy"] for service in _services(root).values()} == {"never"}


def test_the_user_sees_which_plugins_come_from_other_people(
    root: Path, capsys: pytest.CaptureFixture[str]
) -> None:
    _install(root, "not-in-the-factory", "This file is wrong, but nobody reads it.")

    assert _launch(root) == 0

    assert capsys.readouterr().err == (
        "Warning: The plugin acme-robotics is not a part of Estafet, and it has all rights of the "
        "scheduler. Use only plugins from people whom you trust.\n"
    )


@pytest.mark.parametrize(
    ("devices", "problem"),
    [
        (
            DEVICES.replace("Eye 1", "Eye 2"),
            (
                "inspection-1: The start command has no simulated machine Acme Robotics Eye 1. "
                "Write its Docker image in plugins/acme-robotics/simulated-devices.yaml."
            ),
        ),
        (
            DEVICES.replace("kind: arm", "kind: machine"),
            "arm-2: The start command has no simulated arm Acme Robotics Arm 1.",
        ),
        (
            DEVICES.replace("acme-eye:1.0", "$(acme)"),
            "The plugin acme-robotics: simulated-devices.yaml, $.devices[0].image: '$(acme)'",
        ),
        (
            DEVICES + "  - { kind: machine, vendor: Acme Robotics, model: Eye 1, image: b }\n",
            (
                "The plugin acme-robotics: simulated-devices.yaml has 2 images for the machine "
                "Acme Robotics Eye 1."
            ),
        ),
        ("devices: []", "The plugin acme-robotics: simulated-devices.yaml, $.devices: [] "),
    ],
)
def test_a_wrong_file_of_a_plugin_stops_the_start(
    root: Path, capsys: pytest.CaptureFixture[str], devices: str, problem: str
) -> None:
    _install(root, "acme-robotics", devices)

    assert _launch(root) == 1

    assert capsys.readouterr().err.startswith(problem)


def test_a_plugin_without_the_file_uses_the_standard_programs(
    root: Path, capsys: pytest.CaptureFixture[str]
) -> None:
    shutil.copy(ROOT / "factories/small.yaml", root / "factories")
    (root / "plugins/okulavo").mkdir()

    assert _launch(root) == 0

    assert _services(root)["inspection-1"]["image"] == "estafet-okulavo-s2:${ESTAFET_TAG:?}"
    assert capsys.readouterr().err.startswith("Warning: The plugin okulavo ")


def test_a_missing_folder_stops_the_start(root: Path, capsys: pytest.CaptureFixture[str]) -> None:
    shutil.rmtree(root / "plugins")

    assert _launch(root) == 1

    assert capsys.readouterr().err.startswith(
        "arm-2: The start command has no simulated arm Acme Robotics Arm 1. "
        "The devices of a different vendor need a plugin in plugins/acme-robotics/.\n"
    )


def test_the_run_saves_the_checksums_of_the_plugins(root: Path) -> None:
    library = root / "plugins/acme-robotics/runtimes/library.so"
    library.parent.mkdir()
    library.write_bytes(b"code")
    _install(root, "not-in-the-factory", DEVICES)

    assert _launch(root) == 0

    lines = (root / "run/plugins.txt").read_text(encoding="utf-8").splitlines()
    assert [line.split("  ")[1] for line in lines] == [
        "plugins/acme-robotics/runtimes/library.so",
        "plugins/acme-robotics/simulated-devices.yaml",
    ]
    assert lines[0].startswith(hashlib.sha256(b"code").hexdigest())


def test_a_run_without_such_plugins_has_no_checksums(root: Path) -> None:
    shutil.copy(ROOT / "factories/small.yaml", root / "factories")

    assert _launch(root) == 0

    assert not (root / "run/plugins.txt").exists()


def test_the_schema_is_correct() -> None:
    path = ROOT / "api/plugin-folder/simulated-devices.schema.json"
    Draft202012Validator.check_schema(json.loads(path.read_text(encoding="utf-8")))
