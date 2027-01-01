import itertools
import json
import math
import shutil
from pathlib import Path
from typing import Any
from xml.etree import ElementTree as ET

import pytest
import yaml
from estafet_common.arm_kinematics import (
    FOREARM_LENGTH,
    REST_JOINTS,
    SHOULDER_HEIGHT,
    TRAVEL_HEIGHT,
    UPPER_ARM_LENGTH,
    HandPose,
    OutOfReach,
    joints_for,
)
from estafet_common.machine_movements import MACHINE_MOVEMENTS, Slide
from estafet_common.problems_file import Problem, ProblemsFile, read_problems_file
from estafet_common.run_file import Fleet, RunFile, TimeLimit, read_run_file
from estafet_launcher.__main__ import main
from jsonschema import Draft202012Validator

ROOT = Path(__file__).parents[2]
SCENARIOS = ROOT / "scenarios"
# The thickest shape between the shoulder and the wrist.
ARM_RADIUS = 0.05


@pytest.fixture
def root(tmp_path: Path) -> Path:
    """Copy the files that people can change, so that a test can change them too."""
    for folder in ("api", "factories", "scenarios"):
        shutil.copytree(ROOT / folder, tmp_path / folder)
    return tmp_path


def _launch(root: Path, scenario: str = "one-part", *more: str) -> int:
    return main(
        [
            scenario,
            f"--root={root}",
            f"--output={root}/run",
            "--run=run-7",
            "--version=0.1.0+abc",
            *more,
        ]
    )


def _change(path: Path, old: str, new: str) -> None:
    text = path.read_text(encoding="utf-8")
    assert old in text
    path.write_text(text.replace(old, new), encoding="utf-8")


def _remove_storage(root: Path) -> None:
    """Make a factory without a storage rack, so that its floor is free for a test."""
    path = root / "factories/standard.yaml"
    factory = yaml.safe_load(path.read_text(encoding="utf-8"))
    for area in factory["areas"].values():
        area.pop("storage", None)
    path.write_text(yaml.safe_dump(factory), encoding="utf-8")


def _remove_reject_places(root: Path) -> None:
    """Make a factory without the reject places, so that its floor is free for a test."""
    path = root / "factories/standard.yaml"
    factory = yaml.safe_load(path.read_text(encoding="utf-8"))
    rows = factory["areas"]["inspection"]["places"]
    rows[:] = [row for row in rows if row["type"] != "reject"]
    path.write_text(yaml.safe_dump(factory), encoding="utf-8")


def _remove_wash(root: Path) -> None:
    """Make a factory without the wash, so that its floor is free for a test."""
    path = root / "factories/standard.yaml"
    factory = yaml.safe_load(path.read_text(encoding="utf-8"))
    machines = factory["areas"]["machining"]["machines"]
    machines[:] = [machine for machine in machines if machine["name"] != "wash-1"]
    path.write_text(yaml.safe_dump(factory), encoding="utf-8")


def _run(root: Path) -> RunFile:
    run = read_run_file(root / "run/run.json")
    assert isinstance(run, RunFile)
    return run


def _models(root: Path) -> dict[str, ET.Element]:
    # The launcher wrote this file a moment ago.
    world = ET.parse(root / "run/world.sdf").getroot()  # noqa: S314 - see above
    return {model.attrib["name"]: model for model in world.iter("model")}


def _pose(model: ET.Element) -> list[float]:
    return [float(value) for value in (model.findtext("pose") or "").split()]


@pytest.mark.parametrize(
    "scenario",
    [
        "bay",
        "changes",
        "full-run",
        "late-wash",
        "machining",
        "new-part",
        "one-part",
        "storage",
        "three-shapes",
        "two-areas",
        "washing",
    ],
)
def test_the_run_file_obeys_its_schema(root: Path, scenario: str) -> None:
    assert _launch(root, scenario) == 0

    schema = json.loads((root / "api/run-file/run.schema.json").read_text(encoding="utf-8"))
    run = json.loads((root / "run/run.json").read_text(encoding="utf-8"))
    Draft202012Validator(schema).validate(run)


def test_the_run_file_has_all_that_is_necessary_to_do_the_run_again(root: Path) -> None:
    assert _launch(root, "one-part", "--seed=42") == 0

    run = _run(root)
    assert (run.run, run.version, run.seed) == ("run-7", "0.1.0+abc", 42)
    assert run.factory_file == (root / "factories/standard.yaml").read_text(encoding="utf-8")
    assert run.scenario_file == (root / "scenarios/one-part.yaml").read_text(encoding="utf-8")


@pytest.mark.parametrize(
    ("line", "seconds"),
    [("longest_delay: 0.5\n", 0.5), ("", 600.0)],
    ids=["in the file", "standard"],
)
def test_the_run_has_the_longest_delay_of_a_step(root: Path, line: str, seconds: float) -> None:
    _change(root / "factories/standard.yaml", "longest_delay: 600\n", line)

    assert _launch(root) == 0

    assert _run(root).longest_delay == seconds


def test_the_scheduler_gets_the_plugin_data_of_each_device_without_a_change(root: Path) -> None:
    _change(
        root / "factories/standard.yaml",
        "address: http://inspection-1:8080\n",
        "address: any text at all\n        settings: { ask_interval: 0.5, 7: [yes, no] }\n",
    )

    assert _launch(root) == 0

    run = _run(root)
    arm, machine = run.arms[0], run.machines[0]
    assert (arm.plugin, arm.vendor, arm.model) == ("ostrimek", "Ostrimek", "T6")
    assert (arm.address, arm.settings) == ("http://arm-2:50051", {})
    assert (machine.plugin, machine.vendor, machine.model) == ("okulavo", "Okulavo", "S2")
    assert machine.address == "any text at all"
    assert machine.settings == {"ask_interval": 0.5, "7": [True, False]}


def test_the_vendor_and_the_model_select_the_simulated_program(root: Path) -> None:
    # The scheduler checks the name of the plugin. It can be the one of a full standard.
    _change(root / "factories/standard.yaml", "plugin: ostrimek", "plugin: magic")

    assert _launch(root) == 0

    services = _compose(root)["services"]
    images = {name: service["image"].split(":")[0] for name, service in services.items()}
    assert images["arm-1"] == "estafet-brontavel-b6"
    assert images["arm-2"] == "estafet-ostrimek-t6"
    assert images["arm-3"] == "estafet-grumholt-300"
    assert images["cnc-1"] == "estafet-frasmark-m5"
    assert images["inspection-1"] == "estafet-okulavo-s2"
    assert images["storage-robot-1"] == "estafet-stavrack-h20"
    assert images["wash-1"] == "estafet-spulvana-w2"
    assert images["fleet-1"] == "estafet-trolvanti-fleet"
    assert images["vehicle-1"] == images["vehicle-2"] == "estafet-trolvanti-v1"


def test_the_run_has_the_time_limits_of_the_scenario(root: Path) -> None:
    assert _launch(root, "full-run") == 0

    assert _run(root).time_limits == (
        TimeLimit(after="cnc", before="wash", planned=480, maximum=600),
    )


@pytest.mark.parametrize(
    ("old", "new", "reason"),
    [
        (
            "maximum: 600",
            "maximum: 479.5",
            (
                "The time limit from cnc to wash has a maximum of 479.5 s, which is less than the "
                "planned 480 s."
            ),
        ),
        (
            "before: wash",
            "before: oven",
            (
                "The time limit from cnc to oven has the machine type oven, but the scenario "
                "full-run has no programs for it."
            ),
        ),
        (
            "time_limits:\n",
            "time_limits:\n  - { after: cnc, before: wash, planned: 1, maximum: 2 }\n",
            "The scenario full-run has 2 time limits from cnc to wash.",
        ),
    ],
)
def test_a_wrong_time_limit_stops_the_start_with_the_reason(
    root: Path, capsys: pytest.CaptureFixture[str], old: str, new: str, reason: str
) -> None:
    _change(root / "scenarios/full-run.yaml", old, new)

    assert _launch(root, "full-run") == 1

    assert reason in capsys.readouterr().err


def test_the_parts_start_in_the_first_free_places(root: Path) -> None:
    assert _launch(root, "three-shapes") == 0

    assert [(part.name, part.start) for part in _run(root).parts] == [
        ("A1", "waiting-1"),
        ("B1", "waiting-2"),
        ("C1", "waiting-3"),
    ]


def test_the_parts_start_in_the_area_that_has_their_machines(root: Path) -> None:
    assert _launch(root, "machining") == 0

    assert [part.start for part in _run(root).parts] == ["rack-1", "rack-2", "rack-3"]


def test_a_part_with_only_one_possible_area_gets_its_places_first(root: Path) -> None:
    factory, scenario = root / "factories/standard.yaml", root / "scenarios/machining.yaml"
    second = """    machines:
      - name: cnc-2
        type: cnc
        vendor: Frasmark
        model: M5
        plugin: frasmark
        address: opc.tcp://cnc-2:4840
        position: [3.3, 0.0]
        turn: 90
      - name: inspection-1"""
    _change(factory, "    machines:\n      - name: inspection-1", second)
    _change(
        factory, "name: waiting, type: waiting, count: 6", "name: waiting, type: waiting, count: 1"
    )
    _change(
        scenario, "cnc: { 1: 30, 2: 45, 3: 20 }", "{ cnc: { 1: 30, 3: 20 }, inspection: { 1: 20 } }"
    )
    _change(scenario, "programs:\n  {", "programs: {")
    _change(scenario, "steps: [cnc/2]", "steps: [inspection/1]")
    _remove_storage(root)

    assert _launch(root, "machining") == 0

    starts = {part.name: part.start for part in _run(root).parts}
    assert starts == {"A1": "rack-1", "B1": "waiting-1", "C1": "rack-2"}


def test_the_type_of_a_machine_selects_its_model(root: Path) -> None:
    assert _launch(root) == 0

    models = _models(root)
    shapes = {
        name: {shape.attrib["name"] for shape in models[f"{name}-moving-parts"].iter("visual")}
        for name in ("cnc-1", "inspection-1", "wash-1")
    }
    assert "spindle_visual" in shapes["cnc-1"] - shapes["inspection-1"] - shapes["wash-1"]
    assert "camera_visual" in shapes["inspection-1"] - shapes["cnc-1"] - shapes["wash-1"]
    assert "nozzle_0_visual" in shapes["wash-1"] - shapes["cnc-1"] - shapes["inspection-1"]


def test_each_machine_has_a_signal_light_with_the_name_that_the_world_program_uses(
    root: Path,
) -> None:
    assert _launch(root) == 0

    models = _models(root)
    for machine in _run(root).machines:
        [body] = models[machine.name].iter("link")
        lights = [shape for shape in body.iter("visual") if shape.attrib["name"] == "light_visual"]
        assert (body.attrib["name"], len(lights)) == ("body", 1)


def test_each_moving_part_has_a_joint_and_a_motor_and_touches_nothing(root: Path) -> None:
    assert _launch(root) == 0

    models = _models(root)
    for machine in _run(root).machines:
        moving = models[f"{machine.name}-moving-parts"]
        assert _pose(moving) == _pose(models[machine.name])
        assert not list(moving.iter("collision"))
        parts = MACHINE_MOVEMENTS[machine.type]
        carrier = "world"
        for part, joint, motor in zip(
            parts, moving.iter("joint"), moving.iter("plugin"), strict=True
        ):
            assert (joint.findtext("parent"), joint.findtext("child")) == (carrier, part.name)
            assert motor.findtext("joint_name") == joint.attrib["name"]
            assert motor.findtext("topic") == f"/{machine.name}/{part.name}"
            assert float(motor.findtext("cmd_max") or 0) == pytest.approx(part.speed)
            carrier = part.name


def _lowest_points(moving: ET.Element, machine_type: str) -> tuple[float, float]:
    """Return the lowest point of the moving parts at the start, and while the machine works."""
    at_start, at_work, way = math.inf, math.inf, 0.0
    for part, link in zip(MACHINE_MOVEMENTS[machine_type], moving.iter("link"), strict=True):
        if isinstance(part, Slide) and part.axis == (0, 0, 1):
            way += min(part.stops)
        for shape in link.iter("visual"):
            size = shape.findtext(".//size")
            height = float(size.split()[2] if size else shape.findtext(".//length") or 0)
            bottom = _pose(shape)[2] - height / 2
            at_start, at_work = min(at_start, bottom), min(at_work, bottom + way)
    return at_start, at_work


@pytest.mark.parametrize("scenario", [path.stem for path in sorted(SCENARIOS.glob("*.yaml"))])
def test_the_moving_parts_touch_no_part_and_no_arm(root: Path, scenario: str) -> None:
    assert _launch(root, scenario) == 0
    run, models = _run(root), _models(root)
    places = {place.name: place for place in run.places}
    space = 0.03

    for machine in run.machines:
        place = places[machine.name]
        arm = next(arm for arm in run.arms if arm.area == machine.area)
        at_start, at_work = _lowest_points(models[f"{machine.name}-moving-parts"], machine.type)
        # While the machine works, the arm is away.
        assert at_work > place.z + max(part.height for part in run.parts) + space
        # While the arm is there, the moving parts are in their start position. The arm comes from
        # its rest position.
        way = math.dist((arm.x, arm.y), (place.x, place.y))
        above = joints_for(HandPose(way, 0.0, place.z + TRAVEL_HEIGHT, 0.0))
        assert not isinstance(above, OutOfReach)
        for step in range(101):
            _, shoulder, elbow, *_ = (
                a + (b - a) * step / 100 for a, b in zip(REST_JOINTS, above, strict=True)
            )
            for share in (0.0, 0.25, 0.5, 0.75, 1.0):
                x = UPPER_ARM_LENGTH * math.sin(shoulder)
                x += share * FOREARM_LENGTH * math.sin(shoulder + elbow)
                z = SHOULDER_HEIGHT + UPPER_ARM_LENGTH * math.cos(shoulder)
                z += share * FOREARM_LENGTH * math.cos(shoulder + elbow)
                near_the_moving_parts = abs(x - way) < 0.2
                assert not near_the_moving_parts or z + ARM_RADIUS + space < at_start


def test_the_moving_parts_are_away_before_the_arm_comes() -> None:
    """The arm opens its fingers for 0.4 seconds, and then it needs time for its way."""
    for parts in MACHINE_MOVEMENTS.values():
        for part in parts:
            if isinstance(part, Slide) and part.axis == (0, 0, 1):
                assert -min(part.stops) / part.speed < 0.7


def test_each_object_stands_where_the_factory_file_says(root: Path) -> None:
    assert _launch(root) == 0

    models = _models(root)
    assert _pose(models["arm-2"])[:2] == [4.0, 0.0]
    assert _pose(models["inspection-1"]) == pytest.approx([4.7, 0, 0, 0, 0, math.radians(270)])
    assert _pose(models["waiting"])[:2] == [4.0, 0.55]
    # The first of six places is 2.5 distances of 0.15 m to the left of the middle.
    assert _pose(models["B1"])[:2] == pytest.approx([3.625, 0.55])


def test_an_object_moves_in_3d_when_its_position_in_the_factory_file_changes(root: Path) -> None:
    factory = root / "factories/standard.yaml"
    _change(factory, "[4.7, 0.0]\n        turn: 270", "[4.6, 0.1]\n        turn: 280")
    _change(factory, "count: 6, position: [4.0, 0.55]", "count: 3, position: [4.1, 0.5], turn: 90")
    _remove_reject_places(root)

    assert _launch(root) == 0

    models = _models(root)
    assert _pose(models["inspection-1"]) == pytest.approx(
        [4.6, 0.1, 0, 0, 0, math.radians(280)], abs=1e-4
    )
    # The row turned by 90 degrees, so its first place is now in front of the middle.
    assert _pose(models["waiting"]) == pytest.approx([4.1, 0.5, 0, 0, 0, math.pi / 2], abs=1e-4)
    assert _pose(models["B1"])[:2] == pytest.approx([4.1, 0.5 - 0.15])
    machine = next(place for place in _run(root).places if place.name == "inspection-1")
    assert (machine.x, machine.y) == (4.6, 0.1)


@pytest.mark.parametrize(
    ("scenario", "arm_name"),
    [("one-part", "arm-2"), ("machining", "arm-1"), ("bay", "arm-3")],
)
def test_the_window_looks_at_the_arm_that_gets_the_first_part(
    root: Path, scenario: str, arm_name: str
) -> None:
    assert _launch(root, scenario) == 0
    layout = (root / "run/window.config").read_text(encoding="utf-8")
    window = ET.fromstring(f"<gui>{layout}</gui>")  # noqa: S314 - the launcher wrote this file
    camera = window.findtext(".//camera_pose")

    x, y, _, _, _, turn = map(float, (camera or "").split())
    arm = next(arm for arm in _run(root).arms if arm.name == arm_name)

    assert math.atan2(arm.y - y, arm.x - x) == pytest.approx(turn, abs=0.1)


def test_no_two_objects_in_one_model_have_the_same_name(root: Path) -> None:
    """Gazebo loads nothing when a joint and a link have the same name."""
    assert _launch(root, "three-shapes") == 0

    for model in _models(root).values():
        names = [child.attrib["name"] for child in model if child.tag in {"joint", "link"}]
        assert len(names) == len(set(names))


def _compose(root: Path) -> dict[str, Any]:
    content: dict[str, Any] = yaml.safe_load(
        (root / "run/compose.yaml").read_text(encoding="utf-8")
    )
    return content


def test_only_the_device_programs_and_the_world_are_on_the_network_of_the_world_link(
    root: Path,
) -> None:
    assert _launch(root) == 0

    services = _compose(root)["services"]
    on_link = {name for name, service in services.items() if "link" in service.get("networks", [])}
    devices = {"arm-1", "arm-2", "arm-3", "cnc-1", "inspection-1", "storage-robot-1", "wash-1"}
    vehicles = {"vehicle-1", "vehicle-2"}
    assert on_link == {"world", *devices, *vehicles}
    assert services["scheduler"]["networks"] == ["devices"]
    assert services["world"]["networks"] == {
        "devices": {"aliases": ["world-clock"]},
        "link": {"aliases": ["world-link"]},
        "problems": {"aliases": ["world-problems"]},
    }


def test_only_the_web_server_can_send_a_problem_to_the_world(root: Path) -> None:
    assert _launch(root) == 0

    services = _compose(root)["services"]
    on_network = {
        name for name, service in services.items() if "problems" in service.get("networks", [])
    }
    assert on_network == {"world", "web-proxy"}
    assert _compose(root)["networks"]["problems"] == {"internal": True}


def test_only_the_fleet_manager_and_the_vehicles_are_on_the_network_of_the_broker(
    root: Path,
) -> None:
    assert _launch(root) == 0

    networks = {
        name: service.get("networks", []) for name, service in _compose(root)["services"].items()
    }
    on_network = {name for name, names in networks.items() if "vehicles" in names}
    assert on_network == {"vehicle-broker", "fleet-1", "vehicle-1", "vehicle-2"}
    assert networks["vehicle-broker"] == ["vehicles"]


def test_a_factory_without_vehicles_has_no_broker(root: Path) -> None:
    _remove_vehicles(root)

    assert _launch(root) == 0

    assert "vehicle-broker" not in _compose(root)["services"]


def test_other_computers_cannot_connect_to_the_programs(root: Path) -> None:
    assert _launch(root) == 0

    ports = {
        name: service["ports"]
        for name, service in _compose(root)["services"].items()
        if "ports" in service
    }
    assert ports == {"web-proxy": ["127.0.0.1:${ESTAFET_PORT:?}:8080"]}


def test_all_programs_of_a_run_can_be_in_one_control_group(root: Path) -> None:
    assert _launch(root, "one-part", "--fast") == 0

    groups = {service.get("cgroup_parent") for service in _compose(root)["services"].values()}
    assert groups == {"${ESTAFET_CONTROL_GROUP:-}"}


def test_the_scheduler_stops_before_the_devices_and_the_devices_before_the_world(
    root: Path,
) -> None:
    assert _launch(root) == 0

    services = _compose(root)["services"]
    devices = {"arm-1", "arm-2", "arm-3", "cnc-1", "inspection-1", "storage-robot-1", "wash-1"}
    vehicles = {"vehicle-1", "vehicle-2"}
    after = {name: service.get("depends_on", {}).keys() for name, service in services.items()}
    others = {"world", "web-proxy", "vehicle-broker", "fleet-1"}
    assert after["scheduler"] == {*others, *devices, *vehicles}
    assert after["fleet-1"] == {"world", "vehicle-broker", *vehicles}
    for device in devices:
        assert after[device] == {"world"}
    for vehicle in vehicles:
        assert after[vehicle] == {"world", "vehicle-broker"}


def test_a_different_factory_can_replace_the_one_in_the_scenario(root: Path) -> None:
    text = (root / "factories/standard.yaml").read_text(encoding="utf-8")
    (root / "factories/other.yaml").write_text(
        text.replace("name: standard", "name: other"), encoding="utf-8"
    )

    assert _launch(root, "one-part", "--factory=other") == 0

    assert _run(root).factory == "other"


@pytest.mark.parametrize(
    ("file", "change", "problem"),
    [
        ("factories/standard.yaml", ("count: 6", "count: 0"), "$.areas.inspection.places[0].count"),
        ("factories/standard.yaml", ("plugin: ostrimek", "plugin: 7"), "7 is not of type"),
        ("factories/standard.yaml", ("model: S2", "model: ''"), "machines[0].model"),
        (
            "factories/standard.yaml",
            ("model: T6", "model: T9"),
            "arm-2: The start command has no simulated arm Ostrimek T9.",
        ),
        (
            "factories/standard.yaml",
            ("vendor: Okulavo\n        model: S2", "vendor: Ostrimek\n        model: T6"),
            "inspection-1: The start command has no simulated machine Ostrimek T6.",
        ),
        (
            "factories/standard.yaml",
            ("name: arm-2", "name: arm-2\n      x: 1"),
            "'x' was unexpected",
        ),
        ("factories/standard.yaml", ("name: arm-2", "name: inspection-1"), "not unique"),
        ("factories/standard.yaml", ("name: arm-2", "name: waiting"), "waiting is not unique"),
        ("factories/standard.yaml", ("name: arm-2", "name: world"), "world is reserved"),
        ("scenarios/one-part.yaml", ("B: 1", "B: 7"), "not enough waiting places"),
        ("scenarios/one-part.yaml", ("inspection/1", "inspection/2"), "program inspection/2"),
        ("scenarios/one-part.yaml", ("inspection/1", "oven/1"), "has no oven machine"),
        ("scenarios/one-part.yaml", ("parts: { B: 1 }", "parts: { D: 1 }"), "D has no route"),
        ("factories/standard.yaml", ("name: arm-2", 'name: "arm-2\\n"'), "not possible in a text"),
        (
            "factories/standard.yaml",
            ("inspection:\n", '"inspection\\n":\n'),
            "not possible in a text",
        ),
        (
            "factories/standard.yaml",
            ("arm_move: 17", "arm_move: 1.0e+300"),
            "$.planned_times.arm_move",
        ),
        ("factories/standard.yaml", ("delay: 600", "delay: 0"), "$.longest_delay: 0"),
        ("factories/standard.yaml", ("delay: 600", "delay: -5"), "$.longest_delay: -5"),
        ("factories/standard.yaml", ("delay: 600", "delay: 86401"), "$.longest_delay: 86401"),
        ("scenarios/one-part.yaml", ("1: 20", "1: 1.0e+300"), "1e+300 is greater than the maximum"),
        ("scenarios/one-part.yaml", ("1: 20", "99999999999: 20"), "99999999999"),
    ],
)
def test_a_wrong_file_stops_the_start_with_the_reason(
    root: Path,
    capsys: pytest.CaptureFixture[str],
    file: str,
    change: tuple[str, str],
    problem: str,
) -> None:
    _change(root / file, *change)

    assert _launch(root) == 1

    assert problem in capsys.readouterr().err
    assert not (root / "run").exists()


@pytest.mark.parametrize(
    ("name", "reason"),
    [
        ("[one: }", "Line 2: "),
        ("!!map 5", "Line 2: "),
        ("2026-99-99", "month must be in"),
        ("&a [*a]", "a value is inside itself."),
    ],
)
def test_a_file_that_is_not_yaml_stops_the_start_with_one_sentence(
    root: Path, capsys: pytest.CaptureFixture[str], name: str, reason: str
) -> None:
    text = f"version: 1\nname: {name}\n"
    (root / "scenarios/one-part.yaml").write_text(text, encoding="utf-8")

    assert _launch(root) == 1

    (error,) = capsys.readouterr().err.splitlines()
    assert error.startswith(f"one-part.yaml cannot be read: {reason}")


def test_a_file_that_is_not_utf_8_stops_the_start_with_the_reason(
    root: Path, capsys: pytest.CaptureFixture[str]
) -> None:
    (root / "scenarios/one-part.yaml").write_bytes(b"name: caf\xe9\n")

    assert _launch(root) == 1

    assert capsys.readouterr().err.startswith("one-part.yaml cannot be read: ")


def test_a_whole_number_can_have_a_decimal_point(root: Path) -> None:
    _change(root / "factories/standard.yaml", "count: 6", "count: 6.0")
    _change(root / "scenarios/three-shapes.yaml", "{ A: 1, B: 1, C: 1 }", "{ A: 1.0, B: 0, C: 1 }")
    _add_problems(root, "[{ part: A1, step: 1.0, extra_seconds: 300.0 }]")

    assert _launch(root, "three-shapes") == 0

    assert [part.name for part in _run(root).parts] == ["A1", "C1"]


@pytest.mark.parametrize(
    ("accepts", "reason"),
    [
        ("shapes: [plate, tube]", "it does not accept the shape block"),
        ("materials: [plastic]", "it does not accept the material steel"),
        ("max_width: 0.04", "the width 0.05 m is more than 0.04 m"),
        ("max_mass: 0.5", "the mass 0.6 kg is more than 0.5 kg"),
    ],
)
def test_a_part_that_no_device_accepts_on_its_route_stops_the_start(
    root: Path, capsys: pytest.CaptureFixture[str], accepts: str, reason: str
) -> None:
    factory = root / "factories/standard.yaml"
    _change(factory, "accepts: { max_width: 0.08, max_mass: 1.0 }", f"accepts: {{ {accepts} }}")
    _change(factory, "model: S2\n", f"model: S2\n        accepts: {{ {accepts} }}\n")

    assert _launch(root) == 1

    assert capsys.readouterr().err.splitlines() == [
        f"No arm in the area inspection accepts the part type B (arm-2: {reason}).",
        (f"No inspection machine in the factory accepts the part type B (inspection-1: {reason})."),
    ]


def test_a_part_type_that_the_run_does_not_have_can_be_too_heavy(root: Path) -> None:
    _change(root / "factories/standard.yaml", "max_mass: 1.0", "max_mass: 0.5")
    _change(root / "scenarios/three-shapes.yaml", "{ A: 1, B: 1, C: 1 }", "{ A: 1, B: 0, C: 1 }")

    assert _launch(root, "three-shapes") == 0

    # The type B is the only one with more than 0.5 kg.
    assert _run(root).arms[0].accepted_types == ("A", "C")
    assert _run(root).machines[0].accepted_types == ("A", "B", "C")


def test_a_part_can_have_exactly_the_maximum_width_and_mass(root: Path) -> None:
    _change(
        root / "factories/standard.yaml",
        "max_width: 0.08, max_mass: 1.0",
        "max_width: 0.05, max_mass: 0.6",
    )

    assert _launch(root) == 0


def test_an_arm_must_reach_only_the_places_of_its_area(
    root: Path, capsys: pytest.CaptureFixture[str]
) -> None:
    # The arm of the other area stands beside this place.
    _change(root / "factories/standard.yaml", "position: [4.7, 0.0]", "position: [0.7, 4.0]")
    _remove_wash(root)

    assert _launch(root) == 1

    assert capsys.readouterr().err == "The place inspection-1 is out of the reach of arm-2.\n"


def test_one_machine_that_accepts_the_part_is_sufficient(root: Path) -> None:
    first = "        position: [4.7, 0.0]\n        turn: 270\n"
    second = """      - name: inspection-2
        type: inspection
        vendor: Okulavo
        model: S2
        plugin: okulavo
        accepts: { shapes: [plate] }
        address: http://inspection-2:8080
        position: [3.3, 0.0]
        turn: 90
"""
    _change(root / "factories/standard.yaml", first, first + second)
    _remove_storage(root)

    assert _launch(root) == 0

    machines = {machine.name: machine.accepted_types for machine in _run(root).machines}
    assert machines["inspection-1"] == ("B",)
    assert machines["inspection-2"] == ()


@pytest.mark.parametrize(
    ("position", "touches"),
    [
        ("[4.7, 0.0]", False),
        ("[4.64, 0.2]", True),
        # The machine has a turn, so its corners are nearer to the rack than its sides.
        ("[4.55, 0.1]\n        turn: 315", False),
        ("[4.55, 0.2]\n        turn: 315", True),
        # A corner of the machine points to the long side of the rack, and does not touch it.
        ("[3.45, 0.0]\n        turn: 290", False),
    ],
)
def test_two_objects_that_touch_stop_the_start(
    root: Path, capsys: pytest.CaptureFixture[str], position: str, *, touches: bool
) -> None:
    old = "[4.7, 0.0]\n        turn: 270"
    new = position if "turn" in position else f"{position}\n        turn: 270"
    if new != old:
        _change(root / "factories/standard.yaml", old, new)
    _remove_storage(root)
    _remove_reject_places(root)

    assert _launch(root) == int(touches)

    problem = "The objects inspection-1 and waiting touch each other."
    assert (problem in capsys.readouterr().err) == touches


def test_a_machine_that_touches_the_arm_stops_the_start(
    root: Path, capsys: pytest.CaptureFixture[str]
) -> None:
    _change(root / "factories/standard.yaml", "[4.7, 0.0]", "[4.25, 0.0]")

    assert _launch(root) == 1

    assert "The objects arm-2 and inspection-1 touch each other." in capsys.readouterr().err


def test_a_place_that_the_arm_cannot_reach_stops_the_start(
    root: Path, capsys: pytest.CaptureFixture[str]
) -> None:
    _change(root / "factories/standard.yaml", "[4.7, 0.0]", "[4.85, 0.0]")

    assert _launch(root) == 1

    assert capsys.readouterr().err == "The place inspection-1 is out of the reach of arm-2.\n"


def _add_problems(root: Path, text: str) -> None:
    with (root / "scenarios/three-shapes.yaml").open("a", encoding="utf-8") as scenario:
        scenario.write(f"problems: {text}\n")


def test_only_the_world_gets_the_planned_problems(root: Path) -> None:
    _add_problems(
        root,
        "[{ part: A1, step: 1, extra_seconds: 300 }, { part: C1, step: 1, inspection: rejected }]",
    )

    assert _launch(root, "three-shapes") == 0

    problems = read_problems_file(root / "run/problems.json")
    assert problems == ProblemsFile(
        (
            Problem("A1", 1, extra_seconds=300, rejected=False),
            Problem("C1", 1, extra_seconds=0, rejected=True),
        )
    )
    has_problems = {
        name
        for name, service in _compose(root)["services"].items()
        if any("problems.json" in volume for volume in service["volumes"])
    }
    assert has_problems == {"world"}


@pytest.mark.parametrize(
    ("problems", "reason"),
    [
        (
            "[{ part: A2, step: 1, extra_seconds: 1 }]",
            "The run has no part A2, but the scenario has a problem for it.",
        ),
        (
            "[{ part: A1, step: 2, extra_seconds: 1 }]",
            "The route of the part A1 has no step 2, but the scenario has a problem for it.",
        ),
        (
            "[{ part: A1, step: 1, extra_seconds: 1 }, { part: A1, step: 1, extra_seconds: 2 }]",
            "The step 1 of the part A1 has more than one problem in the scenario.",
        ),
        ("[{ part: A1, step: 1 }]", "three-shapes.yaml, $.problems[0]"),
        ("[{ part: A1, step: 1, extra_seconds: -5 }]", "$.problems[0].extra_seconds"),
        ("[{ part: A1, step: 1, extra_seconds: 1.0e+300 }]", "$.problems[0].extra_seconds"),
        ("[{ part: A1, step: 1, step: 2 }]", "the name 'step' is there two times."),
        (
            "[{ part: A1, step: 1, extra_seconds: .nan }]",
            "three-shapes.yaml, $.problems[0].extra_seconds: nan is not a finite number",
        ),
    ],
)
def test_a_problem_that_does_not_fit_to_the_run_stops_the_start(
    root: Path, capsys: pytest.CaptureFixture[str], problems: str, reason: str
) -> None:
    _add_problems(root, problems)

    assert _launch(root, "three-shapes") == 1

    assert reason in capsys.readouterr().err
    assert not (root / "run").exists()


def test_only_an_inspection_can_reject_a_part(
    root: Path, capsys: pytest.CaptureFixture[str]
) -> None:
    _change(root / "scenarios/three-shapes.yaml", "inspection", "cnc")
    _add_problems(root, "[{ part: A1, step: 1, inspection: rejected }]")

    assert _launch(root, "three-shapes") == 1

    assert capsys.readouterr().err == "The step 1 of the part A1 is not an inspection.\n"


def test_the_order_numbers_of_all_runs_are_in_one_file(root: Path) -> None:
    assert _launch(root) == 0

    scheduler = _compose(root)["services"]["scheduler"]
    folder = Path(scheduler["environment"]["OrderNumbers"]).parent
    # The folder with the history is different for each run.
    assert f"${{ESTAFET_NUMBERS:?}}:{folder}" in scheduler["volumes"]


def test_a_fast_run_has_the_same_data_and_no_3d_world(root: Path) -> None:
    assert _launch(root, "three-shapes") == 0
    slow = _run(root)
    assert _compose(root)["services"]["arm-2"]["command"] == ["arm-2"]
    shutil.rmtree(root / "run")

    assert _launch(root, "three-shapes", "--fast") == 0

    assert _run(root) == slow
    assert not (root / "run/world.sdf").exists()
    services = _compose(root)["services"]
    movers = {"arm-1", "arm-2", "arm-3", "storage-robot-1", "vehicle-1", "vehicle-2"}
    devices = {"cnc-1", "inspection-1", "wash-1", "fleet-1", *movers}
    assert services.keys() == {"world", *devices, "vehicle-broker", "web-proxy", "scheduler"}
    assert services["world"]["image"].startswith("estafet-world-fast:")
    assert "devices" not in services["world"]
    for mover in movers:
        assert services[mover]["command"] == [mover, "--planned-moves"]


def _speeds(root: Path) -> tuple[str | None, list[str]]:
    """Return the speed in the 3D world, and the command of the program that reports it."""
    world = ET.parse(root / "run/world.sdf")  # noqa: S314 - the launcher wrote this file
    return (
        world.findtext("world/physics/real_time_factor"),
        _compose(root)["services"]["world"]["command"],
    )


def test_a_run_has_the_speed_of_the_real_factory(root: Path) -> None:
    assert _launch(root) == 0

    assert _speeds(root) == ("1", ["simulate", "--speed", "1"])


def test_the_speed_changes_only_the_3d_world(root: Path) -> None:
    assert _launch(root) == 0
    run, services = _run(root), _compose(root)["services"]
    shutil.rmtree(root / "run")

    assert _launch(root, "one-part", "--speed", "1.5") == 0

    assert _speeds(root) == ("1.5", ["simulate", "--speed", "1.5"])
    assert _run(root) == run
    other = _compose(root)["services"]
    del services["world"], other["world"]
    assert other == services


@pytest.mark.parametrize("speed", ["0.9", "2.1", "-1", "nan", "inf", "fast"])
def test_a_wrong_speed_stops_the_start_with_the_reason(
    root: Path, capsys: pytest.CaptureFixture[str], speed: str
) -> None:
    with pytest.raises(SystemExit):
        _launch(root, "one-part", f"--speed={speed}")

    assert "argument --speed" in capsys.readouterr().err
    assert not (root / "run").exists()


def test_a_missing_scenario_stops_the_start_with_the_reason(
    root: Path, capsys: pytest.CaptureFixture[str]
) -> None:
    assert _launch(root, "nothing") == 1

    assert "nothing.yaml cannot be read" in capsys.readouterr().err


def test_a_machine_type_that_the_factory_does_not_have_stops_the_start(
    root: Path, capsys: pytest.CaptureFixture[str]
) -> None:
    _change(root / "factories/standard.yaml", "type: inspection", "type: oven")

    assert _launch(root) == 1

    assert capsys.readouterr().err.splitlines() == [
        (
            "inspection-1: The 3D world has no model for the machine type oven, only for cnc, "
            "inspection, wash."
        ),
        "The factory has no inspection machine for the part type B.",
    ]


@pytest.mark.parametrize("seed", ["0", "-5", "3000000000", "one"])
def test_a_wrong_seed_stops_the_start_with_the_reason(
    root: Path, capsys: pytest.CaptureFixture[str], seed: str
) -> None:
    with pytest.raises(SystemExit) as stop:
        _launch(root, "one-part", f"--seed={seed}")

    assert stop.value.code != 0
    assert "--seed" in capsys.readouterr().err
    assert not (root / "run").exists()


def _remove_vehicles(root: Path) -> None:
    """Make a factory without vehicles and docks."""
    path = root / "factories/standard.yaml"
    factory = yaml.safe_load(path.read_text(encoding="utf-8"))
    del factory["fleet_manager"], factory["vehicles"], factory["planned_times"]["vehicle_trip"]
    for area in factory["areas"].values():
        del area["docks"]
    path.write_text(yaml.safe_dump(factory), encoding="utf-8")


def _fleet(root: Path) -> Fleet:
    fleet = _run(root).fleet
    assert fleet is not None
    return fleet


def test_the_fleet_has_the_data_of_the_factory_file(root: Path) -> None:
    assert _launch(root) == 0

    fleet = _fleet(root)
    assert (fleet.manager.name, fleet.manager.plugin) == ("fleet-1", "trolvanti")
    assert (fleet.manager.vendor, fleet.manager.model) == ("Trolvanti", "Fleet")
    assert [(vehicle.name, vehicle.model, vehicle.start) for vehicle in fleet.vehicles] == [
        ("vehicle-1", "V1", "bay-dock-1"),
        ("vehicle-2", "V1", "bay-dock-2"),
    ]
    assert [dock.name for dock in fleet.docks] == [
        "inspection-dock-1",
        "inspection-dock-2",
        "machining-dock-1",
        "machining-dock-2",
        "bay-dock-1",
        "bay-dock-2",
    ]


def test_the_planned_time_of_a_transport_comes_from_the_length_of_the_way(root: Path) -> None:
    assert _launch(root) == 0
    before = {(item.start_area, item.end_area): item for item in _fleet(root).planned_transports}
    assert before.keys() == set(itertools.permutations(("inspection", "machining", "bay"), 2))
    shutil.rmtree(root / "run")
    _change(root / "factories/standard.yaml", "per_meter: 2.6", "per_meter: 5.2")

    assert _launch(root) == 0

    for item in _fleet(root).planned_transports:
        old = before[item.start_area, item.end_area].duration - 5
        assert old > 2.6 * 4
        assert item.duration - 5 == pytest.approx(2 * old, abs=0.2)


def test_the_planned_time_is_for_the_shortest_way_around_the_objects(root: Path) -> None:
    path = root / "factories/standard.yaml"
    factory = yaml.safe_load(path.read_text(encoding="utf-8"))
    area = factory["areas"]["machining"]
    # The docks of the area are now behind it, so each way goes around its objects.
    for entry in [area["arm"], *area["machines"], *area["places"], *area["docks"]]:
        x, y = entry["position"]
        entry["position"] = [round(x + 2, 3), round(y - 8, 3)]
    path.write_text(yaml.safe_dump(factory, sort_keys=False), encoding="utf-8")

    assert _launch(root) == 0

    assert {
        (item.start_area, item.end_area): item.duration for item in _fleet(root).planned_transports
    } == {
        ("bay", "inspection"): 17.7,
        ("bay", "machining"): 27.1,
        ("inspection", "bay"): 17.7,
        ("inspection", "machining"): 23.2,
        ("machining", "bay"): 27.1,
        ("machining", "inspection"): 23.2,
    }


def test_each_vehicle_stands_in_its_dock_in_the_3d_world(root: Path) -> None:
    assert _launch(root) == 0

    models = _models(root)
    assert _pose(models["vehicle-1"]) == pytest.approx([0.65, -0.35, 0, 0, 0, math.pi], abs=1e-4)
    assert _pose(models["vehicle-2"]) == pytest.approx([0.65, 0.35, 0, 0, 0, math.pi], abs=1e-4)


def test_a_part_can_start_in_an_area_that_does_not_have_all_machines_of_its_route(
    root: Path,
) -> None:
    assert _launch(root, "two-areas") == 0

    assert [part.start for part in _run(root).parts] == ["rack-1", "rack-2", "rack-3"]


def test_a_factory_does_not_need_vehicles(root: Path) -> None:
    _remove_vehicles(root)

    assert _launch(root) == 0

    assert _run(root).fleet is None


def test_a_part_cannot_leave_its_area_without_vehicles(
    root: Path, capsys: pytest.CaptureFixture[str]
) -> None:
    _remove_vehicles(root)

    assert _launch(root, "two-areas") == 1

    assert capsys.readouterr().err.splitlines() == [
        f"The area machining has no inspection machine for the part type {name}." for name in "ABC"
    ]


def test_the_check_looks_at_the_devices_of_all_areas_on_the_route(
    root: Path, capsys: pytest.CaptureFixture[str]
) -> None:
    _change(root / "factories/standard.yaml", "max_width: 0.08, max_mass: 1.0", "max_mass: 0.5")

    assert _launch(root, "two-areas") == 1

    assert capsys.readouterr().err == (
        "No arm in the area inspection accepts the part type B "
        "(arm-2: the mass 0.6 kg is more than 0.5 kg).\n"
    )


def test_the_last_area_needs_a_waiting_place_for_each_part(
    root: Path, capsys: pytest.CaptureFixture[str]
) -> None:
    _change(
        root / "factories/standard.yaml",
        "name: waiting, type: waiting, count: 6",
        "name: waiting, type: waiting, count: 2",
    )

    assert _launch(root, "two-areas") == 1

    assert capsys.readouterr().err == (
        "The area inspection has 2 waiting places, but the parts that start and end there need 3.\n"
    )


@pytest.mark.parametrize(
    ("change", "problem"),
    [
        (
            ("start: bay/dock-1", "start: machining/dock-7"),
            "vehicle-1: The factory has no dock machining/dock-7.",
        ),
        (
            ("start: bay/dock-1", "start: bay/dock-2"),
            "More than one vehicle starts at the dock bay/dock-2.",
        ),
        (
            ("      - { name: dock-2, position: [0.35, 3.35] }\n", ""),
            "The area machining has 1 docks, but it needs one for each of the 2 vehicles.",
        ),
        (
            ("name: dock-1, position: [3.65, -0.65]", "name: dock-1, position: [3.9, -0.2]"),
            "The object arm-2 is in the way of the dock inspection-dock-1.",
        ),
        (
            ("name: dock-2, position: [0.35, 3.35]", "name: dock-2, position: [-0.05, 3.35]"),
            "A vehicle in the dock machining-dock-1 is in the way of machining-dock-2.",
        ),
        (
            ("name: dock-1, position: [3.65, -0.65]", "name: dock-1, position: [3.65, -0.9]"),
            "The place inspection-dock-1 is out of the reach of arm-2.",
        ),
        (
            (", vehicle_trip: { fixed: 5, per_meter: 2.6 }", ""),
            "The factory has vehicles, but no planned time for vehicle_trip.",
        ),
        (
            ("model: Fleet", "model: Fleet 2"),
            "fleet-1: The start command has no simulated fleet manager Trolvanti Fleet 2.",
        ),
        (
            ("position: [0.35, 3.35]", "position: [0.35, 3.35], turn: 180"),
            "In front of the dock machining-dock-2, arm-1 is too near for a turn.",
        ),
        (
            (
                "name: vehicle-1, vendor: Trolvanti, model: V1",
                "name: vehicle-1, vendor: A/b, model: V1",
            ),
            "vehicle-1: The start command has no simulated vehicle A/b V1.",
        ),
        (("name: vehicle-1", "name: vehicle-broker"), "The name vehicle-broker is reserved."),
        (("name: vehicle-1", "name: web-proxy"), "The name web-proxy is reserved."),
        (("name: vehicle-1", "name: arm-1"), "The name arm-1 is not unique."),
    ],
)
def test_a_wrong_fleet_stops_the_start_with_the_reason(
    root: Path, capsys: pytest.CaptureFixture[str], change: tuple[str, str], problem: str
) -> None:
    _change(root / "factories/standard.yaml", *change)

    assert _launch(root) == 1

    assert problem in capsys.readouterr().err.splitlines()


def test_a_dock_that_no_vehicle_can_reach_stops_the_start(
    root: Path, capsys: pytest.CaptureFixture[str]
) -> None:
    # Rows of places are around the front of the docks, and the space between them is too narrow.
    walls = "".join(
        f"      - {{ name: wall-{name}, type: waiting, count: 20, "
        f"position: [{x}, {y}], turn: {turn} }}\n"
        for name, x, y, turn in (
            ("left", 2.6, -1.4, 90),
            ("right", 5.4, -1.4, 90),
            ("front", 4.0, -3.0, 0),
        )
    )
    _change(
        root / "factories/standard.yaml",
        "    docks:\n      - { name: dock-1, position: [3",
        walls + "    docks:\n      - { name: dock-1, position: [3",
    )

    assert _launch(root) == 1

    assert "No vehicle can drive from the dock inspection-dock-1 to machining-dock-1." in (
        capsys.readouterr().err.splitlines()
    )
