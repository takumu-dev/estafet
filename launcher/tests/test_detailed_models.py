"""The detailed models are only for the eyes, and they agree with the simple shapes."""

import itertools
import json
import math
import shutil
import struct
from collections.abc import Iterator, Sequence
from compression import zstd
from pathlib import Path
from typing import Any
from xml.etree import ElementTree as ET

import pytest
from estafet_common.machine_movements import MACHINE_MOVEMENTS, Slide
from estafet_launcher.__main__ import main

ROOT = Path(__file__).parents[2]
MODELS = ROOT / "models"
FOLDER_OF_THE_WORLD = "file:///opt/estafet-models/"
# How far small pieces, such as a handle, can be outside the simple shapes, in metres.
MARGIN = 0.02
# The simple shapes leave a gap along the arm at each joint, and they have no motors beside it.
MARGIN_ALONG_JOINTS = 0.1
MARGIN_BESIDE_JOINTS = 0.04
LINKS_WITH_JOINTS = {"turret", "upper_arm", "forearm", "hand"} | {
    part.name for parts in MACHINE_MOVEMENTS.values() for part in parts
}
# Only the first and the last piece of a rack have legs. The standard factory has racks with two
# places and with more.
PIECES_WITH_LEGS = {
    (rack, f"place_{index}")
    for rack, last in (
        ("waiting", 5),
        ("reject-back", 3),
        ("reject-front", 1),
        ("rack", 5),
        ("bay-left", 4),
        ("bay-back", 4),
        ("bay-right", 4),
    )
    for index in (0, last)
}
ARM_FINGERS = {"left_finger", "right_finger"}
ARM_PARTS = {"base", "turret", "upper_arm", "forearm", "hand", "palm"} | ARM_FINGERS

type Point = tuple[float, float, float]
# The smallest and the largest value on each axis.
type Limits = tuple[tuple[float, float], ...]


@pytest.fixture
def root(tmp_path: Path) -> Path:
    """Copy the files that people can change, so that a test can change them too."""
    for folder in ("api", "factories", "models", "scenarios"):
        shutil.copytree(ROOT / folder, tmp_path / folder)
    return tmp_path


def _models(root: Path) -> dict[str, ET.Element]:
    arguments = ["two-areas", f"--root={root}", f"--output={root}/run", "--run=r", "--version=0"]
    assert main(arguments) == 0
    # The launcher wrote this file a moment ago.
    world = ET.parse(root / "run/world.sdf").getroot()  # noqa: S314 - see above
    return {model.attrib["name"]: model for model in world.iter("model")}


def _files(model: ET.Element) -> dict[str, Path]:
    """Return the file of each detailed part."""
    return {
        shape.attrib["name"].removesuffix("_visual"): MODELS / uri.removeprefix(FOLDER_OF_THE_WORLD)
        for shape in model.iter("visual")
        if (uri := shape.findtext("geometry/mesh/uri"))
    }


def _box(low: Sequence[float], high: Sequence[float]) -> Iterator[Point]:
    """Return the eight corners of a box."""
    (x, y, z) = zip(low, high, strict=True)
    yield from itertools.product(x, y, z)


def _turn(point: Point, quaternion: Sequence[float]) -> Point:
    x, y, z, w = quaternion
    rows = (
        (1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)),
        (2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)),
        (2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)),
    )
    a, b, c = (sum(k * v for k, v in zip(row, point, strict=True)) for row in rows)
    return a, b, c


def _move(point: Point, offset: Sequence[float]) -> Point:
    x, y, z = (a + b for a, b in zip(point, offset, strict=True))
    return x, y, z


def _corners(file: Path) -> Iterator[Point]:
    """Return the corners of the box around each object in a glTF file."""
    data = file.read_bytes()
    (length,) = struct.unpack_from("<I", data, 12)
    content: dict[str, Any] = json.loads(data[20 : 20 + length])
    for node in content["nodes"]:
        assert not node.keys() & {"children", "matrix"}
        scale = node.get("scale", (1, 1, 1))
        for primitive in content["meshes"][node["mesh"]]["primitives"]:
            box = content["accessors"][primitive["attributes"]["POSITION"]]
            for corner in _box(box["min"], box["max"]):
                x, y, z = (length * factor for length, factor in zip(corner, scale, strict=True))
                turned = _turn((x, y, z), node.get("rotation", (0, 0, 0, 1)))
                yield _move(turned, node.get("translation", (0, 0, 0)))


def _simple_corners(geometry: ET.Element) -> Iterator[Point]:
    """Return the corners of the box around a simple shape."""
    if size := geometry.findtext("box/size"):
        half = [float(value) / 2 for value in size.split()]
    else:
        radius = float(geometry.findtext("*/radius") or "")
        length = geometry.findtext("cylinder/length")
        half = [radius, radius, float(length) / 2 if length else radius]
    yield from _box([-value for value in half], half)


def _limits(link: ET.Element) -> Limits:
    """Return the box around all that people see of a link, in the frame of the link."""
    points: list[Point] = []
    for shape in link.iter("visual"):
        *offset, roll, pitch, yaw = map(float, (shape.findtext("pose") or "").split())
        # Only turns around x are in use.
        assert (pitch, yaw) == (0, 0)
        turn = (math.sin(roll / 2), 0, 0, math.cos(roll / 2))
        geometry = shape.find("geometry")
        assert geometry is not None
        uri = geometry.findtext("mesh/uri")
        corners = (
            _corners(MODELS / uri.removeprefix(FOLDER_OF_THE_WORLD))
            if uri
            else _simple_corners(geometry)
        )
        points += (_move(_turn(corner, turn), offset) for corner in corners)
    return tuple((min(values), max(values)) for values in zip(*points, strict=True))


def _links(models: dict[str, ET.Element]) -> dict[tuple[str, str], ET.Element]:
    return {
        (name, link.attrib["name"]): link
        for name, model in models.items()
        for link in model.iter("link")
        if name != "floor"
    }


@pytest.mark.parametrize(
    ("names", "folder", "parts"),
    [
        (
            ("cnc-1", "cnc-1-moving-parts"),
            "frasmark-m5",
            {"body", "light", "head", "carriage", "tool"},
        ),
        (
            ("inspection-1", "inspection-1-moving-parts"),
            "okulavo-s2",
            {"body", "light", "carriage", "probe"},
        ),
        (
            ("wash-1", "wash-1-moving-parts"),
            "spulvana-w2",
            {"body", "light", "lift", "spray_arm"},
        ),
        (("arm-1",), "brontavel-b6", ARM_PARTS),
        (("arm-2",), "ostrimek-t6", ARM_PARTS),
        (("arm-3",), "grumholt-300", ARM_PARTS),
        (
            ("storage-robot-1-rack",),
            "stavrack-h20",
            {"cell", "end", "foot", "tie", "sign", "transfer"}
            | {"floor_rail", "floor_rail_end", "top_rail", "top_rail_end"},
        ),
        (("vehicle-1",), "trolvanti-v1", {"body", "left_wheel", "right_wheel"}),
        (("rack",), "rack", {"place", "left_end", "right_end"}),
        (("bay-left",), "bay", {"place", "left_end", "right_end"}),
        (("A1",), "plate-aluminum-120x50x25", {"body"}),
        (("B1",), "block-steel-50x50x80", {"body"}),
        (("C1",), "tube-plastic-50x50x80", {"body"}),
    ],
)
def test_each_object_has_its_detailed_model(
    root: Path, names: tuple[str, ...], folder: str, parts: set[str]
) -> None:
    models = _models(root)

    files = {part: file for name in names for part, file in _files(models[name]).items()}
    assert files == {part: MODELS / folder / f"{part}.glb" for part in parts}
    assert all(file.is_file() for file in files.values())


def test_the_mast_of_the_storage_robot_has_one_piece_for_each_row(root: Path) -> None:
    files = _files(_models(root)["storage-robot-1"])

    masts = {f"mast_{row}": "mast" for row in range(4)}
    others = {part: part for part in ("chassis", "head", "carriage", "stage", "fork")}
    assert {part: file.stem for part, file in files.items()} == masts | others


def test_a_device_without_a_detailed_model_has_its_simple_shapes(root: Path) -> None:
    factory = root / "factories/standard.yaml"
    text = factory.read_text(encoding="utf-8")
    factory.write_text(text.replace("model: M5", "model: M6"), encoding="utf-8")

    models = _models(root)

    assert not _files(models["cnc-1"])
    assert "roof_visual" in {shape.attrib["name"] for shape in models["cnc-1"].iter("visual")}


def test_a_part_with_a_different_size_has_its_simple_shapes(root: Path) -> None:
    scenario = root / "scenarios/two-areas.yaml"
    text = scenario.read_text(encoding="utf-8")
    scenario.write_text(text.replace("[0.12, 0.05, 0.025]", "[0.10, 0.05, 0.025]"), "utf-8")

    models = _models(root)

    assert not _files(models["A1"])
    assert _files(models["B1"])


def test_a_row_has_one_piece_of_the_rack_for_each_place(root: Path) -> None:
    factory = root / "factories/standard.yaml"
    text = factory.read_text(encoding="utf-8")
    factory.write_text(
        text.replace("name: rack, type: waiting, count: 6", "name: rack, type: waiting, count: 3"),
        "utf-8",
    )

    rack = _models(root)["rack"]

    pieces = [link for link in rack.iter("link") if link.attrib["name"] != "body"]
    assert [set(_files(piece)) for piece in pieces] == [
        {"left_end", "place"},
        {"place"},
        {"place", "right_end"},
    ]
    assert [float((piece.findtext("pose") or "").split()[0]) for piece in pieces] == [
        -0.15,
        0,
        0.15,
    ]


def test_a_detailed_model_does_not_change_the_solid_shapes(root: Path) -> None:
    with_details = _models(root)
    shutil.rmtree(root / "models")
    simple = _models(root)

    for name, model in simple.items():
        solids = [ET.tostring(shape) for shape in model.iter("collision")]
        assert [ET.tostring(shape) for shape in with_details[name].iter("collision")] == solids


def test_the_world_program_can_set_the_color_of_a_detailed_light(root: Path) -> None:
    [light] = [
        shape
        for shape in _models(root)["cnc-1"].iter("visual")
        if shape.attrib["name"] == "light_visual"
    ]

    assert light.find("geometry/mesh") is not None
    assert light.find("material/diffuse") is not None


def test_the_world_uses_each_file_in_the_folder_of_a_model(root: Path) -> None:
    used = {file for model in _models(root).values() for file in _files(model).values()}

    # A folder can also have the model of an object that the standard factory does not have.
    folders = {file.parent for file in used}
    assert used == {file for folder in folders for file in folder.glob("*.glb")}


def test_each_detailed_part_has_the_size_of_its_simple_shapes(root: Path) -> None:
    detailed = _links(_models(root))
    shutil.rmtree(root / "models")
    simple = _links(_models(root))

    assert detailed.keys() == simple.keys()
    for name, link in detailed.items():
        if link.find("visual") is None:
            continue
        if name[1].startswith("place_") and name not in PIECES_WITH_LEGS:
            continue
        margins = (
            (MARGIN_BESIDE_JOINTS, MARGIN_BESIDE_JOINTS, MARGIN_ALONG_JOINTS)
            if name[1] in LINKS_WITH_JOINTS
            else (MARGIN, MARGIN, MARGIN)
        )
        for limits, expected, margin in zip(
            _limits(link), _limits(simple[name]), margins, strict=True
        ):
            assert limits == pytest.approx(expected, abs=margin), name


def test_the_detailed_parts_have_exactly_their_size(root: Path) -> None:
    models = _models(root)

    for name, size in {
        "A1": (0.12, 0.05, 0.025),
        "B1": (0.05, 0.05, 0.08),
        "C1": (0.05, 0.05, 0.08),
    }.items():
        [link] = models[name].iter("link")
        for (low, high), length in zip(_limits(link), size, strict=True):
            assert (low, high) == pytest.approx((-length / 2, length / 2), abs=0.0005), name


def test_detailed_moving_parts_do_not_go_lower_than_the_simple_ones(root: Path) -> None:
    def lowest(models: dict[str, ET.Element]) -> dict[str, float]:
        return {
            name: min(_limits(link)[2][0] for link in model.iter("link"))
            for name, model in models.items()
            if name.endswith("-moving-parts")
        }

    detailed = lowest(_models(root))
    shutil.rmtree(root / "models")

    for name, height in lowest(_models(root)).items():
        assert detailed[name] > height - 0.001


def test_the_beam_of_the_wash_holds_the_head_also_when_it_is_down(root: Path) -> None:
    [lift, _] = MACHINE_MOVEMENTS["wash"]
    assert isinstance(lift, Slide)
    detailed = _models(root)
    shutil.rmtree(root / "models")
    simple = _models(root)

    [beam] = (s for s in simple["wash-1"].iter("visual") if s.attrib["name"] == "beam_visual")
    middle, thickness = (
        float((beam.findtext(path) or "").split()[2]) for path in ("pose", "geometry/box/size")
    )
    for models in (detailed, simple):
        head = _links(models)["wash-1-moving-parts", "lift"]
        assert _limits(head)[2][1] + min(lift.stops) > middle + thickness / 2 + 0.05


def _blocks(project: Path) -> Iterator[bytes]:
    """Return the type of each block in a Blender project."""
    data = zstd.decompress(project.read_bytes())
    assert data.startswith(b"BLENDER17-01v")
    position = 17
    while position < len(data):
        kind, _, _, length, _ = struct.unpack_from("<4siQqq", data, position)
        yield kind.rstrip(b"\0")
        position += 32 + length


@pytest.mark.parametrize("project", sorted(MODELS.glob("*/*.blend")), ids=lambda path: path.stem)
def test_a_blender_project_has_no_script_and_no_path_of_a_computer(project: Path) -> None:
    text_block = b"TX"
    assert text_block not in set(_blocks(project))

    for file in project.parent.iterdir():
        # Blender keeps a previous version with a different ending, and it can have such a path.
        assert file.suffix in {".blend", ".glb"}
        data = file.read_bytes()
        data = zstd.decompress(data) if file.suffix == ".blend" else data
        for folder in (b"/home/", b"/Users/", b"\\Users\\"):
            assert folder not in data
