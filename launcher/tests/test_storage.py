"""The storage rack of the factory file in the run file, in the checks and in the 3D world."""

import math
import shutil
from collections.abc import Callable
from pathlib import Path
from typing import Any
from xml.etree import ElementTree as ET

import pytest
import yaml
from estafet_common.run_file import Place, RunFile, StorageRobot, read_run_file
from estafet_launcher.__main__ import main

ROOT = Path(__file__).parents[2]
INSPECTION, MACHINING = "inspection", "machining"


@pytest.fixture
def root(tmp_path: Path) -> Path:
    """Copy the files that people can change, so that a test can change them too."""
    for folder in ("api", "factories", "scenarios"):
        shutil.copytree(ROOT / folder, tmp_path / folder)
    return tmp_path


class Files:
    """The factory and the scenario of a test. A test changes them before the start."""

    def __init__(self, root: Path) -> None:
        self._root = root
        self.factory: dict[str, Any] = self._read("factories/standard.yaml")
        self.scenario: dict[str, Any] = self._read("scenarios/storage.yaml")

    @property
    def storage(self) -> dict[str, Any]:
        """The storage rack of the standard factory."""
        rack: dict[str, Any] = self.factory["areas"][INSPECTION]["storage"]
        return rack

    def start(self) -> int:
        """Write the files, and return the exit code of the start command."""
        for name, content in (
            ("factories/standard.yaml", self.factory),
            ("scenarios/storage.yaml", self.scenario),
        ):
            (self._root / name).write_text(yaml.safe_dump(content), encoding="utf-8")
        output = f"--output={self._root}/run"
        return main(["storage", f"--root={self._root}", output, "--run=r", "--version=0"])

    def run(self) -> RunFile:
        """Return the run file that the start command wrote."""
        run = read_run_file(self._root / "run/run.json")
        assert isinstance(run, RunFile)
        return run

    def _read(self, name: str) -> dict[str, Any]:
        content: dict[str, Any] = yaml.safe_load((self._root / name).read_text(encoding="utf-8"))
        return content


@pytest.fixture
def files(root: Path) -> Files:
    return Files(root)


def _storage_robot(run: RunFile) -> tuple[StorageRobot, dict[str, Place]]:
    [robot] = run.storage_robots
    return robot, {place.name: place for place in run.places}


def test_the_rows_and_the_columns_come_from_the_factory_file(files: Files) -> None:
    files.storage.update(rows=2, columns=3)

    assert files.start() == 0

    robot, places = _storage_robot(files.run())
    assert [cell.place for cell in robot.cells] == [
        f"storage-{row}-{column}" for row in (1, 2) for column in (1, 2, 3)
    ]
    assert {places[cell.place].type for cell in robot.cells} == {"storage"}
    assert (robot.incoming, robot.outgoing) == ("storage-in", "storage-out")
    assert places["storage-in"].type == places["storage-out"].type == "transfer"


def test_the_robot_has_the_data_of_the_factory_file(files: Files) -> None:
    files.factory["planned_times"]["storage_move"] = 12
    files.storage["robot"]["settings"] = {"ask_interval": 0.5}

    assert files.start() == 0

    robot, _ = _storage_robot(files.run())
    assert (robot.name, robot.area, robot.plugin) == ("storage-robot-1", INSPECTION, "storage-soap")
    assert (robot.vendor, robot.model) == ("Stavrack", "H20")
    assert robot.address == "http://storage-robot-1:8080"
    assert robot.settings == {"ask_interval": 0.5}
    assert robot.planned_move == 12


@pytest.mark.parametrize("turn", [90, 80])
def test_the_places_turn_with_the_rack(files: Files, turn: float) -> None:
    files.storage["turn"] = turn

    assert files.start() == 0

    robot, places = _storage_robot(files.run())
    incoming, outgoing = places["storage-in"], places["storage-out"]
    middle = ((incoming.x + outgoing.x) / 2, (incoming.y + outgoing.y) / 2)
    assert middle == pytest.approx((3.35, 0.0))
    # The turn of a row is the direction of its long side, and the cells are 90 degrees to its left.
    to_cells = math.radians(turn + 90)
    first, last = places["storage-1-1"], places["storage-4-5"]
    for place, distance in ((incoming, -0.22), (outgoing, -0.22), (first, 0.22), (last, 0.22)):
        x, y = place.x - robot.x, place.y - robot.y
        assert x * math.cos(to_cells) + y * math.sin(to_cells) == pytest.approx(distance)
        assert place.turn == pytest.approx(to_cells)

    def to_the_left(place: Place) -> float:
        """Return how far a place is to the left, for a person in front of the rack."""
        return (place.y - robot.y) * math.cos(to_cells) - (place.x - robot.x) * math.sin(to_cells)

    assert to_the_left(incoming) == pytest.approx(0.16)
    assert to_the_left(first) == pytest.approx(0.32)
    assert to_the_left(last) == pytest.approx(-0.32)
    assert (first.z, last.z) == pytest.approx((0.30, 0.96))
    # The arm puts parts on the transfer places as on all other surfaces.
    assert incoming.z == outgoing.z == places["waiting-1"].z


def test_the_parts_start_in_the_cells_and_end_there(files: Files) -> None:
    assert files.start() == 0

    parts = files.run().parts
    assert [(part.name, part.start) for part in parts] == [
        ("A1", "storage-1-1"),
        ("B1", "storage-1-2"),
    ]
    assert {part.end_type for part in parts} == {"storage"}


def test_a_waiting_place_is_never_a_cell(files: Files) -> None:
    for route in files.scenario["routes"].values():
        route.update(start="waiting", end="storage")

    assert files.start() == 0

    assert [part.start for part in files.run().parts] == ["waiting-1", "waiting-2"]


def test_a_part_that_starts_in_storage_starts_in_the_area_with_the_rack(files: Files) -> None:
    files.scenario["programs"] = {"cnc": {1: 30}}
    for route in files.scenario["routes"].values():
        route["steps"] = ["cnc/1"]

    assert files.start() == 0

    assert files.run().parts[0].start == "storage-1-1"


@pytest.mark.parametrize(
    ("size", "accepted"),
    [
        ([0.05, 0.05, 0.15], True),
        ([0.05, 0.05, 0.16], False),
        ([0.13, 0.05, 0.05], True),
        ([0.14, 0.05, 0.05], False),
        # A narrow part falls into the gap for the fork.
        ([0.05, 0.04, 0.05], False),
    ],
)
def test_the_robot_accepts_only_parts_that_fit_into_a_cell(
    files: Files, size: list[float], *, accepted: bool
) -> None:
    files.scenario["types"]["B"]["size"] = size
    files.scenario["routes"]["B"] = {
        "start": "waiting",
        "steps": ["inspection/1"],
        "end": "waiting",
    }

    assert files.start() == 0

    assert ("B" in files.run().storage_robots[0].accepted_types) == accepted


def _without_time(files: Files) -> None:
    del files.factory["planned_times"]["storage_move"]


def _with_one_row(files: Files) -> None:
    files.storage["rows"] = 1


def _without_rack(files: Files) -> None:
    del files.factory["areas"][INSPECTION]["storage"]


def _with_light_parts_only(files: Files) -> None:
    files.storage["robot"]["accepts"] = {"max_mass": 0.5}


def _with_light_parts_only_at_the_start(files: Files) -> None:
    _with_light_parts_only(files)
    for route in files.scenario["routes"].values():
        route["end"] = "waiting"


def _from_an_area_to_a_weak_arm(files: Files) -> None:
    files.scenario["programs"] = {"cnc": {1: 30}}
    files.scenario["routes"]["B"] = {"start": "waiting", "steps": ["cnc/1"], "end": "storage"}
    files.scenario["parts"] = {"B": 1}
    files.factory["areas"][INSPECTION]["arm"]["accepts"]["max_mass"] = 0.5


def _with_high_parts(files: Files) -> None:
    files.scenario["types"]["B"]["size"] = [0.05, 0.05, 0.16]


def _with_one_cell_too_few(files: Files) -> None:
    files.storage.update(rows=2, columns=2)
    files.scenario["parts"] = {"A": 2, "B": 3}


def _with_a_full_end(files: Files) -> None:
    files.storage.update(rows=2, columns=2)
    files.scenario["parts"] = {"A": 2, "B": 3}
    for route in files.scenario["routes"].values():
        route["start"] = "waiting"


def _with_a_different_plugin(files: Files) -> None:
    files.storage["robot"]["plugin"] = "arm-grpc"


def _with_the_name_of_the_arm(files: Files) -> None:
    files.storage["robot"]["name"] = "arm-2"


def _too_far_away(files: Files) -> None:
    files.storage["position"] = [3.2, 0.0]


def _in_a_row(files: Files) -> None:
    files.storage["position"] = [3.5, 0.4]


def _behind_a_dock(files: Files) -> None:
    files.storage["position"] = [3.8, 0.0]


def _in_an_area_without_vehicles(files: Files) -> None:
    del files.factory["fleet_manager"], files.factory["vehicles"]
    del files.factory["planned_times"]["vehicle_trip"]
    for area in files.factory["areas"].values():
        del area["docks"]
    files.scenario["programs"] = {"cnc": {1: 30}}
    for route in files.scenario["routes"].values():
        route.update(start="waiting", steps=["cnc/1"])


@pytest.mark.parametrize(
    ("change", "problem"),
    [
        (
            _without_time,
            "The factory has a storage rack, but no planned time for storage_move.",
        ),
        (
            _with_one_row,
            "standard.yaml, $.areas.inspection.storage.rows: 1 is less than the minimum of 2",
        ),
        (_without_rack, "The factory has not enough storage places."),
        (
            _with_light_parts_only,
            (
                "The storage rack in the area inspection does not accept the part type B "
                "(storage-robot-1: the mass 0.6 kg is more than 0.5 kg)."
            ),
        ),
        (
            _with_light_parts_only_at_the_start,
            (
                "The storage rack in the area inspection does not accept the part type B "
                "(storage-robot-1: the mass 0.6 kg is more than 0.5 kg)."
            ),
        ),
        (
            _from_an_area_to_a_weak_arm,
            (
                "No arm in the area inspection accepts the part type B "
                "(arm-2: the mass 0.6 kg is more than 0.5 kg)."
            ),
        ),
        (
            _with_high_parts,
            (
                "The storage rack in the area inspection does not accept the part type B "
                "(storage-robot-1: the height 0.16 m is more than 0.15 m)."
            ),
        ),
        (_with_one_cell_too_few, "The factory has not enough storage places."),
        (
            _with_a_full_end,
            (
                "The area inspection has 4 storage places, but the parts that start and end there "
                "need 5."
            ),
        ),
        (
            _with_a_different_plugin,
            (
                "storage-robot-1: The start command has no simulated storage robot for the plugin "
                "arm-grpc."
            ),
        ),
        (_with_the_name_of_the_arm, "The name arm-2 is not unique."),
        (_too_far_away, "The place storage-in is out of the reach of arm-2."),
        (_in_a_row, "The objects storage-robot-1-table and waiting touch each other."),
        (
            _behind_a_dock,
            "The object storage-robot-1-rack is in the way of the dock inspection-dock-1.",
        ),
        (
            _in_an_area_without_vehicles,
            "The area machining has no storage rack for the part type A.",
        ),
    ],
)
def test_a_storage_rack_that_does_not_fit_stops_the_start(
    files: Files, capsys: pytest.CaptureFixture[str], change: Callable[[Files], None], problem: str
) -> None:
    change(files)

    assert files.start() == 1

    assert problem in capsys.readouterr().err.splitlines()


def test_the_arm_does_not_have_to_reach_the_cells(files: Files) -> None:
    assert files.start() == 0

    run = files.run()
    [arm] = [arm for arm in run.arms if arm.area == INSPECTION]
    cells = [place for place in run.places if place.type == "storage"]
    assert min(math.dist((arm.x, arm.y), (cell.x, cell.y)) for cell in cells) > 1.0


def _models(root: Path) -> dict[str, ET.Element]:
    # The launcher wrote this file a moment ago.
    world = ET.parse(root / "run/world.sdf").getroot()  # noqa: S314 - see above
    return {model.attrib["name"]: model for model in world.iter("model")}


def _numbers(text: str | None) -> list[float]:
    return [float(value) for value in (text or "").split()]


def _solids(model: ET.Element) -> list[tuple[str, tuple[tuple[float, float], ...]]]:
    """Return the name and the limits of each solid box, in the frame of the model."""
    result = []
    for link in model.iter("link"):
        link_pose = _numbers(link.findtext("pose"))
        for shape in link.iter("collision"):
            offset = _numbers(shape.findtext("pose"))
            if link_pose[5]:
                # The rail on the left is a half turn of the one on the right.
                assert link_pose[5] == pytest.approx(math.pi, abs=0.001)
                offset[:2] = -offset[0], -offset[1]
            size = _numbers(shape.findtext("geometry/box/size"))
            limits = tuple(
                (a + b - length / 2, a + b + length / 2)
                for a, b, length in zip(link_pose[:3], offset[:3], size, strict=True)
            )
            result.append((f"{link.attrib['name']}/{shape.attrib['name']}", limits))
    return result


def test_each_place_has_two_supports_and_a_gap_for_the_fork(root: Path, files: Files) -> None:
    assert files.start() == 0

    robot, places = _storage_robot(files.run())
    models = _models(root)
    rack = _solids(models["storage-robot-1-rack"])
    [(_, fork)] = [item for item in _solids(models["storage-robot-1"]) if "tongue" in item[0]]
    fork_width = fork[1][1] - fork[1][0]
    cos, sin = math.cos(robot.turn), math.sin(robot.turn)
    for place in places.values():
        if place.type not in {"storage", "transfer"}:
            continue
        dx, dy = place.x - robot.x, place.y - robot.y
        x, y = dx * cos + dy * sin, dy * cos - dx * sin

        def surface(at: float, *, x: float = x, top: float = place.z) -> float:
            """Return the highest solid surface near the height of the place."""
            tops = [
                z[1]
                for _, (along_x, along_y, z) in rack
                if along_x[0] < x < along_x[1] and along_y[0] < at < along_y[1]
                if z[1] < top + 0.01
            ]
            return max(tops, default=0.0)

        assert surface(y + 0.022) == pytest.approx(place.z)
        assert surface(y - 0.022) == pytest.approx(place.z)
        # There is space around the fork, also below it.
        for side in (-1, 1):
            assert surface(y + side * (fork_width / 2 + 0.003)) < place.z - 0.03


def test_the_robot_has_a_joint_and_a_motor_for_each_axis(root: Path, files: Files) -> None:
    assert files.start() == 0

    robot = _models(root)["storage-robot-1"]
    names = [joint.attrib["name"] for joint in robot.iter("joint")]
    assert names == ["along", "height", "reach", "stage"]
    motors = [plugin for plugin in robot.iter("plugin") if plugin.find("joint_name") is not None]
    assert [motor.findtext("topic") for motor in motors] == [
        f"/storage-robot-1/{name}" for name in names
    ]
    children = [*robot.iter("joint"), *robot.iter("link")]
    assert len({child.attrib["name"] for child in children}) == len(children)


def test_each_axis_moves_in_the_direction_of_its_place(root: Path, files: Files) -> None:
    assert files.start() == 0

    joints = _models(root)["storage-robot-1"].iter("joint")
    assert {joint.attrib["name"]: _numbers(joint.findtext("axis/xyz")) for joint in joints} == {
        # Seen from the transfer places, the robot goes to the right.
        "along": [0, -1, 0],
        "height": [0, 0, 1],
        "reach": [1, 0, 0],
        "stage": [1, 0, 0],
    }


def test_each_motor_is_strong_enough_for_the_highest_speed(root: Path, files: Files) -> None:
    assert files.start() == 0

    # The highest speeds in the program of the robot. The stage goes half of the way of the fork.
    speeds = {"along": 0.6, "height": 0.4, "reach": 0.4, "stage": 0.2}
    for joint in _models(root)["storage-robot-1"].iter("joint"):
        effort = float(joint.findtext("axis/limit/effort") or "nan")
        damping = float(joint.findtext("axis/dynamics/damping") or "nan")
        assert effort > damping * speeds[joint.attrib["name"]]


def test_each_axis_can_go_to_all_places(root: Path, files: Files) -> None:
    assert files.start() == 0

    robot, places = _storage_robot(files.run())
    limits = {
        joint.attrib["name"]: (
            float(joint.findtext("axis/limit/lower") or "nan"),
            float(joint.findtext("axis/limit/upper") or "nan"),
        )
        for joint in _models(root)["storage-robot-1"].iter("joint")
    }
    cos, sin = math.cos(robot.turn), math.sin(robot.turn)
    # The fork goes a little below the surface, and then a little above it.
    below, above = 0.02, 0.02
    for name in (robot.incoming, robot.outgoing, *(cell.place for cell in robot.cells)):
        x, y = places[name].x - robot.x, places[name].y - robot.y
        assert limits["along"][0] < x * sin - y * cos < limits["along"][1]
        assert limits["reach"][0] < x * cos + y * sin < limits["reach"][1]
        assert limits["height"][0] < places[name].z - below - 0.55
        assert places[name].z + above - 0.55 < limits["height"][1]


@pytest.mark.parametrize("size", [(2, 2), (4, 5), (6, 12)])
def test_the_robot_drives_in_its_lane_and_touches_nothing(
    root: Path, files: Files, size: tuple[int, int]
) -> None:
    rows, columns = size
    files.storage.update(rows=rows, columns=columns)
    files.scenario["parts"] = {"A": 1, "B": 1}

    assert files.start() == 0

    models = _models(root)
    joints = {joint.attrib["name"]: joint for joint in models["storage-robot-1"].iter("joint")}

    def limits(joint: str) -> list[float]:
        ends = ("lower", "upper")
        return [float(joints[joint].findtext(f"axis/limit/{end}") or "nan") for end in ends]

    low, high = limits("along")
    down, up = limits("height")
    rack = _solids(models["storage-robot-1-rack"])
    for name, (x, y, z) in _solids(models["storage-robot-1"]):
        # The joint moves the robot against the direction of y.
        way = (y[0] - high, y[1] - low)
        # The carriage and the fork also go up and down.
        lift = (0.0, 0.0) if name.startswith("chassis") else (down, up)
        for other, (other_x, other_y, other_z) in rack:
            apart = x[1] < other_x[0] or other_x[1] < x[0]
            apart |= z[1] + lift[1] < other_z[0] or other_z[1] < z[0] + lift[0]
            assert apart or way[1] < other_y[0] or other_y[1] < way[0], (name, other)


def test_the_window_shows_the_front_of_the_rack_and_the_arm(root: Path, files: Files) -> None:
    assert files.start() == 0

    layout = (root / "run/window.config").read_text(encoding="utf-8")
    window = ET.fromstring(f"<gui>{layout}</gui>")  # noqa: S314 - the launcher wrote this file
    x, y, _, _, _, turn = _numbers(window.findtext(".//camera_pose"))
    robot, places = _storage_robot(files.run())
    [arm] = [arm for arm in files.run().arms if arm.area == INSPECTION]

    # Less than half of the angle that the camera sees.
    half_view = 0.6
    for seen in (arm, places["storage-1-1"], places["storage-1-5"]):
        assert abs(math.atan2(seen.y - y, seen.x - x) - turn) < half_view
    cos, sin = math.cos(robot.turn), math.sin(robot.turn)
    assert (x - robot.x) * cos + (y - robot.y) * sin < 0
