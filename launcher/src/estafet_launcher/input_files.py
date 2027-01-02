"""Reads the files that people write, and checks them against their schemas."""

import json
import math
from collections.abc import Hashable, Iterable, Iterator
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any, Literal, Protocol, cast, override

import msgspec
import yaml
from estafet_common.run_file import EndPlaceType, Material, Shape, TimeLimit, VehicleTrip
from jsonschema import Draft202012Validator, ValidationError


@dataclass(frozen=True, slots=True)
class FileProblems:
    """Why the files cannot be used, with one sentence for each problem."""

    problems: tuple[str, ...]


type DeviceKind = Literal["arm", "machine", "storage robot", "fleet manager"]


class Device(Protocol):
    """What the scheduler needs to speak to a device of any kind."""

    @property
    def name(self) -> str:
        """The name of the device in the factory."""

    @property
    def plugin(self) -> str:
        """The part of the scheduler that knows the device."""

    @property
    def vendor(self) -> str:
        """The company that makes the device."""

    @property
    def model(self) -> str:
        """The name that the vendor gives to this type of device."""

    @property
    def address(self) -> str:
        """Where the scheduler finds the device."""

    @property
    def settings(self) -> dict[str, object]:
        """More settings for the plugin."""


@dataclass(frozen=True, slots=True)
class PlannedTimes:
    """How long the scheduler expects a robot movement to take, in seconds."""

    arm_move: float
    storage_move: float | None = None
    vehicle_trip: VehicleTrip | None = None


@dataclass(frozen=True, slots=True)
class MaterialEntry:
    """A piece that comes from outside. Its shape stays the same when it becomes a part."""

    shape: Shape
    size: tuple[float, float, float]
    material: Material
    mass: float


@dataclass(frozen=True, slots=True, kw_only=True)
class AcceptsEntry:
    """Which parts a device can do. A limit that is None does not exist."""

    shapes: tuple[Shape, ...] | None = None
    materials: tuple[Material, ...] | None = None
    max_width: float | None = None
    max_mass: float | None = None

    def refusal(self, piece: MaterialEntry) -> str | None:
        """Return why the device cannot do parts from this material, or None if it can."""
        width = piece.size[1]
        if self.shapes is not None and piece.shape not in self.shapes:
            return f"it does not accept the shape {piece.shape}"
        if self.materials is not None and piece.material not in self.materials:
            return f"it does not accept the material {piece.material}"
        if self.max_width is not None and width > self.max_width:
            return f"the width {width:g} m is more than {self.max_width:g} m"
        if self.max_mass is not None and piece.mass > self.max_mass:
            return f"the mass {piece.mass:g} kg is more than {self.max_mass:g} kg"
        return None


@dataclass(frozen=True, slots=True, kw_only=True)
class DeviceEntry:
    """What all devices have in the factory file. The scheduler checks the plugin data."""

    name: str
    plugin: str
    vendor: str
    model: str
    address: str
    settings: dict[str, object] = field(default_factory=dict)
    accepts: AcceptsEntry = field(default_factory=AcceptsEntry)


@dataclass(frozen=True, slots=True, kw_only=True)
class ArmEntry(DeviceEntry):
    """An arm in the factory file."""

    position: tuple[float, float]


@dataclass(frozen=True, slots=True, kw_only=True)
class MachineEntry(DeviceEntry):
    """A machine in the factory file. The angle is in degrees."""

    position: tuple[float, float]
    type: str
    turn: float = 0.0


@dataclass(frozen=True, slots=True)
class PlacesEntry:
    """A row of places in the factory file. The angle is in degrees."""

    name: str
    type: Literal["waiting", "bay", "reject"]
    count: int
    position: tuple[float, float]
    turn: float = 0.0


@dataclass(frozen=True, slots=True)
class DockEntry:
    """A dock in the factory file. The angle is in degrees."""

    name: str
    position: tuple[float, float]
    turn: float = 0.0


@dataclass(frozen=True, slots=True)
class AreaEntry:
    """An area in the factory file."""

    arm: ArmEntry
    machines: tuple[MachineEntry, ...] = ()
    places: tuple[PlacesEntry, ...] = ()
    docks: tuple[DockEntry, ...] = ()
    storage: StorageEntry | None = None


@dataclass(frozen=True, slots=True, kw_only=True)
class StorageRobotEntry(DeviceEntry):
    """The robot of a storage rack in the factory file."""


@dataclass(frozen=True, slots=True, kw_only=True)
class StorageEntry:
    """A storage rack in the factory file. The position is the middle of its transfer places.

    The angle is in degrees.
    """

    name: str
    rows: int
    columns: int
    position: tuple[float, float]
    robot: StorageRobotEntry
    turn: float = 0.0


@dataclass(frozen=True, slots=True, kw_only=True)
class FleetManagerEntry:
    """The fleet manager in the factory file. The scheduler checks the plugin data."""

    name: str
    plugin: str
    vendor: str
    model: str
    address: str
    settings: dict[str, object] = field(default_factory=dict)


@dataclass(frozen=True, slots=True)
class VehicleEntry:
    """A vehicle in the factory file. The start is an area and a dock, as in machining/dock-1."""

    name: str
    vendor: str
    model: str
    start: str


@dataclass(frozen=True, slots=True)
class Factory:
    """The contents of a factory file, and its full text."""

    text: str
    name: str
    planned_times: PlannedTimes
    areas: dict[str, AreaEntry]
    fleet_manager: FleetManagerEntry | None = None
    vehicles: tuple[VehicleEntry, ...] = ()
    longest_delay: float = 600.0
    products: str | None = None
    """The name of the products file."""

    @property
    def devices(self) -> tuple[tuple[DeviceKind, Device], ...]:
        """All devices with an address, and their kinds. A vehicle has no address."""
        areas = self.areas.values()
        return (
            *(("arm", area.arm) for area in areas),
            *(("machine", machine) for area in areas for machine in area.machines),
            *(("storage robot", area.storage.robot) for area in areas if area.storage),
            *((("fleet manager", self.fleet_manager),) if self.fleet_manager else ()),
        )


class PartEntry(msgspec.Struct, frozen=True):
    """A part: a piece of material and its steps, for example inspection/1."""

    # The word "from" has a meaning in Python, so a data class cannot have a field with this name.
    material: str = msgspec.field(name="from")
    steps: tuple[str, ...]


@dataclass(frozen=True, slots=True)
class ProductEntry:
    """A product with more than one part: how many parts of each type it has."""

    parts: dict[str, int]


@dataclass(frozen=True, slots=True, kw_only=True)
class Products:
    """The contents of a products file, its full text, and the name of the file for messages."""

    file: str
    text: str
    name: str
    materials: dict[str, MaterialEntry]
    programs: dict[str, dict[str, float]]
    parts: dict[str, PartEntry]
    products: dict[str, ProductEntry] = field(default_factory=dict)
    time_limits: tuple[TimeLimit, ...] = ()

    def parts_of(self, product: str) -> dict[str, int] | None:
        """Return how many parts of each type a product has, or None when nobody can order it.

        Each part is also a product.
        """
        if product in self.parts:
            return {product: 1}
        entry = self.products.get(product)
        return None if entry is None else entry.parts

    @property
    def part_types(self) -> dict[str, MaterialEntry]:
        """The piece of material for each type of part."""
        return {name: self.materials[part.material] for name, part in self.parts.items()}


@dataclass(frozen=True, slots=True)
class StockEntry:
    """The pieces of one material at the start of a run."""

    count: int
    place: EndPlaceType = "storage"


@dataclass(frozen=True, slots=True)
class OrderEntry:
    """An order in the scenario file. The time is in seconds since the start of the first plan."""

    product: str
    quantity: int
    destination: EndPlaceType = "bay"
    time: float | None = None


@dataclass(frozen=True, slots=True, kw_only=True)
class ProblemEntry:
    """What goes wrong in one step of a part. The first step has the number 1."""

    part: str
    step: int
    extra_seconds: float = 0.0
    inspection: Literal["rejected"] | None = None


@dataclass(frozen=True, slots=True, kw_only=True)
class Scenario:
    """The contents of a scenario file, its full text, and the name of the file for messages."""

    file: str
    text: str
    name: str
    factory: str
    stock: dict[str, int | StockEntry]
    orders: tuple[OrderEntry, ...]
    products: str | None = None
    """The name of the products file, when it is not the one of the factory."""
    spare_parts: tuple[OrderEntry, ...] = ()
    problems: tuple[ProblemEntry, ...] = ()

    def stock_of(self, material: str) -> StockEntry:
        """Return the pieces of a material. A number alone is for pieces in a storage rack."""
        entry = self.stock.get(material, 0)
        return StockEntry(entry) if isinstance(entry, int) else entry


@dataclass(frozen=True, slots=True)
class SimulatedDevice:
    """The Docker image that simulates one product.

    With a type and an address, people can select the product in the visual editor.
    """

    kind: DeviceKind
    vendor: str
    model: str
    image: str
    type: str | None = None
    """What the device does. Only a machine has it."""
    address: str | None = None
    """The address of the simulated device, with {name} or {ros_name} in the place of its name.

    A name in ROS has no hyphens, so {ros_name} has underscores in their place.
    """


@dataclass(frozen=True, slots=True)
class SimulatedDevices:
    """The contents of the file with the simulated devices of a plugin, and its full text."""

    text: str
    devices: tuple[SimulatedDevice, ...]


# A larger number has more digits than a float can keep.
_WHOLE_NUMBER_LIMIT = 2**53


class _Loader(yaml.SafeLoader):
    """Reads YAML. The standard loader ignores the first one of two equal names."""

    @override
    def construct_mapping(self, node: yaml.Node, deep: bool = False) -> dict[Hashable, Any]:
        if not isinstance(node, yaml.MappingNode):
            problem = "this value is not a list of names with values"
            raise yaml.MarkedYAMLError(problem=problem, problem_mark=node.start_mark)
        names = set[str]()
        for key, _ in node.value:
            if isinstance(key, yaml.ScalarNode):
                if key.value in names:
                    problem = f"the name {key.value!r} is there two times"
                    raise yaml.MarkedYAMLError(problem=problem, problem_mark=key.start_mark)
                names.add(key.value)
        return super().construct_mapping(node, deep)


def _reason_of(error: Exception) -> str:
    """Explain in one sentence why a file is not readable."""
    if isinstance(error, yaml.MarkedYAMLError) and error.problem_mark is not None:
        return f"Line {error.problem_mark.line + 1}: {error.problem}."
    if isinstance(error, RecursionError):
        return "a value is inside itself."
    return " ".join(str(error).split())


def _as_in_json(value: object) -> object:
    """Return the value as JSON has it.

    YAML reads the key 1 as a number, and in JSON all keys are text. For JSON Schema, 6.0 is a whole
    number.
    """
    if isinstance(value, dict):
        return {str(key): _as_in_json(item) for key, item in value.items()}
    if isinstance(value, list):
        return [_as_in_json(item) for item in value]
    if isinstance(value, float) and value.is_integer() and abs(value) < _WHOLE_NUMBER_LIMIT:
        return int(value)
    return value


def _find_odd_values(value: object, position: str = "$") -> Iterator[WrongValue]:
    """Find what YAML permits and the other programs do not, such as .nan and two lines."""
    if isinstance(value, float) and not math.isfinite(value):
        yield WrongValue(position, f"{value} is not a finite number")
    elif isinstance(value, str) and not value.isprintable():
        yield WrongValue(position, f"{value!r} has a character that is not possible in a text")
    elif isinstance(value, dict):
        for key, item in value.items():
            yield from _find_odd_values(key, position)
            yield from _find_odd_values(item, f"{position}.{key}")
    elif isinstance(value, list):
        for index, item in enumerate(value):
            yield from _find_odd_values(item, f"{position}[{index}]")


@dataclass(frozen=True, slots=True)
class WrongValue:
    """A value in the contents of a file that is not correct."""

    path: str
    """Where the value is, for example $.areas.machining.machines[0].turn."""
    text: str


@dataclass(frozen=True, slots=True)
class WrongContents:
    """Why the contents of a file do not obey their schema."""

    values: tuple[WrongValue, ...]


def _path_of(error: ValidationError) -> str:
    """Return the path in one form for all names. The path of the library has two forms."""
    steps = (f"[{step}]" if isinstance(step, int) else f".{step}" for step in error.absolute_path)
    return f"${''.join(steps)}"


def _check(content: object, schema_path: Path) -> WrongContents | None:
    if odd := tuple(_find_odd_values(content)):
        return WrongContents(odd)
    schema: dict[str, Any] = json.loads(schema_path.read_text(encoding="utf-8"))
    errors = sorted(Draft202012Validator(schema).iter_errors(content), key=lambda e: e.json_path)
    if errors:
        return WrongContents(tuple(WrongValue(_path_of(error), error.message) for error in errors))
    return None


def _parse(text: str) -> object:
    return _as_in_json(yaml.load(text, _Loader))  # noqa: S506 - it is a SafeLoader


def problems_in(file: str, values: Iterable[WrongValue]) -> FileProblems:
    """Return one sentence for each wrong value, with the file and the field."""
    return FileProblems(tuple(f"{file}, {value.path}: {value.text}" for value in values))


def _read_content(path: Path) -> tuple[str, object] | FileProblems:
    """Return the text of a file and its contents, which can have any form."""
    try:
        text = path.read_text(encoding="utf-8")
        return text, _parse(text)
    except (OSError, ValueError, RecursionError, yaml.YAMLError) as error:
        return FileProblems((f"{path.name} cannot be read: {_reason_of(error)}",))


def _checked(file: str, content: object, schema_path: Path) -> dict[str, object] | FileProblems:
    """Return the contents of a file when they obey the schema."""
    wrong = _check(content, schema_path)
    if wrong is not None:
        return problems_in(file, wrong.values)
    # The schema makes sure that the content is an object.
    return cast("dict[str, object]", content)


def _read_checked(path: Path, schema_path: Path) -> tuple[str, dict[str, object]] | FileProblems:
    """Return the text of a file and its contents."""
    read = _read_content(path)
    if isinstance(read, FileProblems):
        return read
    text, content = read
    checked = _checked(path.name, content, schema_path)
    return checked if isinstance(checked, FileProblems) else (text, checked)


def _convert[Contents](
    text: str, content: dict[str, object], contents: type[Contents], **more: str
) -> Contents:
    # The schema makes sure that the content has no field "text", and none with a name in "more".
    return msgspec.convert({**content, "text": text, **more}, contents)


def _read[Contents](
    path: Path, schema_path: Path, contents: type[Contents], **more: str
) -> Contents | FileProblems:
    checked = _read_checked(path, schema_path)
    if isinstance(checked, FileProblems):
        return checked
    text, content = checked
    return _convert(text, content, contents, **more)


def _older_version(file: str, content: object) -> FileProblems | None:
    """Explain the change to a person who has a scenario file of version 1."""
    if not isinstance(content, dict) or content.get("version") != 1:
        return None
    text = (
        "The file has version 1, but in version 2 a scenario has a stock and orders, and a file in "
        "the folder products has the parts with their steps and process times."
    )
    return problems_in(file, [WrongValue("$.version", text)])


def _not_possible_yet(content: dict[str, Any]) -> Iterator[WrongValue]:
    """Find what the schema permits and no run can do yet."""
    for index, _ in enumerate(content.get("deliveries", [])):
        yield WrongValue(f"$.deliveries[{index}]", "Deliveries are not possible yet.")
    for index, order in enumerate(content["orders"]):
        if order.get("urgent", False):
            yield WrongValue(f"$.orders[{index}].urgent", "Urgent orders are not possible yet.")
        if "due" in order:
            text = "A time when an order must be complete is not possible yet."
            yield WrongValue(f"$.orders[{index}].due", text)
    for index, problem in enumerate(content.get("problems", [])):
        if "device" in problem:
            text = "A failure of a full device is not possible yet."
            yield WrongValue(f"$.problems[{index}].device", text)


def _factory_schema(api_folder: Path) -> Path:
    return api_folder / "factory-file/factory.schema.json"


def read_factory(path: Path, api_folder: Path) -> Factory | FileProblems:
    """Read a factory file."""
    return _read(path, _factory_schema(api_folder), Factory)


def read_factory_contents(path: Path, api_folder: Path) -> dict[str, object] | FileProblems:
    """Read a factory file, and return all that is in it as the values of JSON."""
    checked = _read_checked(path, _factory_schema(api_folder))
    if isinstance(checked, FileProblems):
        return checked
    contents: dict[str, object] = msgspec.to_builtins(checked[1])
    return contents


def parse_factory(text: str, api_folder: Path) -> Factory | WrongContents:
    """Read the text of a factory file that a program wrote, so it is correct YAML."""
    content = _parse(text)
    wrong = _check(content, _factory_schema(api_folder))
    if wrong is not None:
        return wrong
    return _convert(text, cast("dict[str, object]", content), Factory)


def read_scenario(path: Path, api_folder: Path) -> Scenario | FileProblems:
    """Read a scenario file."""
    read = _read_content(path)
    if isinstance(read, FileProblems):
        return read
    text, content = read
    if older := _older_version(path.name, content):
        return older
    checked = _checked(path.name, content, api_folder / "scenario-file/scenario.schema.json")
    if isinstance(checked, FileProblems):
        return checked
    if early := tuple(_not_possible_yet(checked)):
        return problems_in(path.name, early)
    return _convert(text, checked, Scenario, file=path.name)


def read_products(path: Path, api_folder: Path) -> Products | FileProblems:
    """Read a products file. Its names can still be wrong: see the folder with the products."""
    schema_path = api_folder / "products-file/products.schema.json"
    return _read(path, schema_path, Products, file=path.name)


def read_simulated_devices(path: Path, api_folder: Path) -> SimulatedDevices | FileProblems:
    """Read the file with the simulated devices of a plugin."""
    schema_path = api_folder / "plugin-folder/simulated-devices.schema.json"
    return _read(path, schema_path, SimulatedDevices)
