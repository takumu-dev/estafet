"""The locks between the parts and the objects that can hold them, in the 3D world."""

from pathlib import Path
from xml.etree import ElementTree as ET

import pytest
from estafet_common.part_locks import holder_links
from estafet_common.run_file import RunFile
from estafet_launcher.testing import FactoryFiles


@pytest.fixture
def run_and_world(tmp_path: Path) -> tuple[RunFile, ET.Element]:
    files = FactoryFiles(tmp_path, "full-run")
    assert files.start() == 0
    # The launcher wrote this file a moment ago.
    world = ET.parse(tmp_path / "run/world.sdf").getroot()  # noqa: S314 - see above
    return files.run(), world


def _models(world: ET.Element) -> dict[str, ET.Element]:
    return {model.attrib["name"]: model for model in world.iter("model")}


def test_one_plugin_makes_all_locks(run_and_world: tuple[RunFile, ET.Element]) -> None:
    _, world = run_and_world

    locks = [
        plugin.attrib
        for plugin in world.iter("plugin")
        if any(word in plugin.attrib["name"] for word in ("Lock", "DetachableJoint"))
    ]

    assert locks == [{"filename": "estafet_part_locks", "name": "estafet::locks::PartLockSystem"}]


def test_each_part_and_each_object_that_can_hold_parts_has_the_link_for_a_lock(
    run_and_world: tuple[RunFile, ET.Element],
) -> None:
    run, world = run_and_world
    models = _models(world)
    links = holder_links(run) | {part.name: "body" for part in run.parts}

    # Without the link, the plugin refuses each lock.
    without = [
        name for name, link in links.items() if models[name].find(f"link[@name='{link}']") is None
    ]

    assert without == []


def test_the_fingers_also_touch_a_part_that_is_locked_to_their_arm(
    run_and_world: tuple[RunFile, ET.Element],
) -> None:
    run, world = run_and_world
    models = _models(world)

    assert {models[arm.name].findtext("self_collide") for arm in run.arms} == {"true"}
