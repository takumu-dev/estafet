"""The detailed models are only for the eyes, and they agree with the simple shapes."""

import json
import math
import shutil
import struct
from collections.abc import Iterator
from compression import zstd
from pathlib import Path
from typing import Any
from xml.etree import ElementTree as ET

import pytest
from estafet_common.machine_movements import MACHINE_MOVEMENTS
from estafet_launcher.__main__ import main

ROOT = Path(__file__).parents[2]
MODELS = ROOT / "models"
FOLDER_OF_THE_WORLD = "file:///opt/estafet-models/"
# How far small parts, such as a handle, can be outside the solid shapes, in metres.
MARGIN = 0.02

type Point = tuple[float, float, float]


@pytest.fixture
def root(tmp_path: Path) -> Path:
    """Copy the files that people can change, so that a test can change them too."""
    for folder in ("api", "factories", "models", "scenarios"):
        shutil.copytree(ROOT / folder, tmp_path / folder)
    return tmp_path


def _models(root: Path) -> dict[str, ET.Element]:
    arguments = ["machining", f"--root={root}", f"--output={root}/run", "--run=r", "--version=0"]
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


def _corners(file: Path) -> Iterator[Point]:
    """Return the corners of the box around each object in a glTF file."""
    data = file.read_bytes()
    (length,) = struct.unpack_from("<I", data, 12)
    content: dict[str, Any] = json.loads(data[20 : 20 + length])
    for node in content["nodes"]:
        x, y, z, w = node.get("rotation", (0, 0, 0, 1))
        matrix = (
            (1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)),
            (2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)),
            (2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)),
        )
        move = node.get("translation", (0, 0, 0))
        for primitive in content["meshes"][node["mesh"]]["primitives"]:
            box = content["accessors"][primitive["attributes"]["POSITION"]]
            for corner in range(8):
                point = [box["max" if corner >> axis & 1 else "min"][axis] for axis in range(3)]
                px, py, pz = (
                    sum(row[axis] * point[axis] for axis in range(3)) + offset
                    for row, offset in zip(matrix, move, strict=True)
                )
                yield px, py, pz


def _solid_corners(model: ET.Element) -> Iterator[Point]:
    for shape in model.iter("collision"):
        x, y, z, *turns = map(float, (shape.findtext("pose") or "").split())
        assert turns == [0, 0, 0]
        size = [float(value) / 2 for value in (shape.findtext("geometry/box/size") or "").split()]
        yield x - size[0], y - size[1], z - size[2]
        yield x + size[0], y + size[1], z + size[2]


def test_the_vendor_and_the_model_select_the_detailed_model(root: Path) -> None:
    models = _models(root)

    files = _files(models["cnc-1"]) | _files(models["cnc-1-moving-parts"])
    assert files == {
        part: MODELS / f"frasmark-m5/{part}.glb"
        for part in ("body", "light", "head", "carriage", "tool")
    }
    assert all(file.is_file() for file in files.values())


def test_a_device_without_a_detailed_model_has_its_simple_shapes(root: Path) -> None:
    factory = root / "factories/standard.yaml"
    text = factory.read_text(encoding="utf-8")
    factory.write_text(text.replace("model: M5", "model: M6"), encoding="utf-8")

    models = _models(root)

    assert not _files(models["cnc-1"])
    assert "roof_visual" in {shape.attrib["name"] for shape in models["cnc-1"].iter("visual")}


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

    assert used == set(MODELS.glob("*/*.glb"))


def test_a_detailed_body_has_the_size_of_its_solid_shapes(root: Path) -> None:
    model = _models(root)["cnc-1"]
    solid = list(zip(*_solid_corners(model), strict=True))
    detailed = list(zip(*_corners(_files(model)["body"]), strict=True))

    for axis in (0, 1):
        assert min(detailed[axis]) == pytest.approx(min(solid[axis]), abs=MARGIN)
        assert max(detailed[axis]) == pytest.approx(max(solid[axis]), abs=MARGIN)
    assert min(detailed[2]) == pytest.approx(0, abs=0.001)


def test_detailed_moving_parts_do_not_go_lower_than_the_simple_ones(root: Path) -> None:
    files = _files(_models(root)["cnc-1-moving-parts"])
    shutil.rmtree(root / "models")
    links = {link.attrib["name"]: link for link in _models(root)["cnc-1-moving-parts"].iter("link")}

    assert files.keys() == {part.name for part in MACHINE_MOVEMENTS["cnc"]}
    lowest = math.inf
    for link in links.values():
        for shape in link.iter("visual"):
            z = float((shape.findtext("pose") or "").split()[2])
            lowest = min(lowest, z - float((shape.findtext(".//size") or "").split()[2]) / 2)
    assert min(z for file in files.values() for _, _, z in _corners(file)) > lowest - 0.001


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
        data = file.read_bytes()
        data = zstd.decompress(data) if file.suffix == ".blend" else data
        for folder in (b"/home/", b"/Users/", b"\\Users\\"):
            assert folder not in data
