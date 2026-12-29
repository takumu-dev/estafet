"""The locks between the parts and the objects that can hold them, in the 3D world."""

from pathlib import Path
from xml.etree import ElementTree as ET

import pytest
from estafet_common.part_locks import holders, holders_of_places, lock_topics
from estafet_common.run_file import RunFile
from estafet_launcher.testing import FactoryFiles

LOCK = "gz::sim::systems::DetachableJoint"


@pytest.fixture
def run_and_models(tmp_path: Path) -> tuple[RunFile, dict[str, ET.Element]]:
    files = FactoryFiles(tmp_path, "full-run")
    assert files.start() == 0
    # The launcher wrote this file a moment ago.
    world = ET.parse(tmp_path / "run/world.sdf").getroot()  # noqa: S314 - see above
    return files.run(), {model.attrib["name"]: model for model in world.iter("model")}


def test_each_object_that_can_hold_parts_has_an_open_lock_for_each_part(
    run_and_models: tuple[RunFile, dict[str, ET.Element]],
) -> None:
    run, models = run_and_models
    robots = {
        **{arm.name: "palm" for arm in run.arms},
        **{vehicle.name: "body" for vehicle in run.vehicles},
        **{robot.name: "fork" for robot in run.storage_robots},
    }
    links = robots | dict.fromkeys(holders_of_places(run).values(), "body")
    assert len(robots) == 6

    for holder, link in links.items():
        locks = [plugin for plugin in models[holder].iter("plugin") if plugin.get("name") == LOCK]

        assert [lock.findtext("child_model") for lock in locks] == [p.name for p in run.parts]
        for lock, part in zip(locks, run.parts, strict=True):
            topics = lock_topics(holder, part.name)
            assert lock.findtext("attach_topic") == topics.close
            assert lock.findtext("detach_topic") == topics.open
            assert lock.findtext("output_topic") == topics.state
            assert lock.findtext("initial_attach") == "false"
            # The simulator does not start with a lock on a link that does not exist.
            assert lock.findtext("parent_link") == link
            assert models[holder].find(f"link[@name='{link}']") is not None
            assert models[part.name].find("link[@name='body']") is not None


def test_no_other_object_has_a_lock(
    run_and_models: tuple[RunFile, dict[str, ET.Element]],
) -> None:
    run, models = run_and_models

    with_locks = {
        name
        for name, model in models.items()
        if any(plugin.get("name") == LOCK for plugin in model.iter("plugin"))
    }

    assert with_locks == holders(run)


def test_the_fingers_also_touch_a_part_that_is_locked_to_their_arm(
    run_and_models: tuple[RunFile, dict[str, ET.Element]],
) -> None:
    run, models = run_and_models

    assert {models[arm.name].findtext("self_collide") for arm in run.arms} == {"true"}
