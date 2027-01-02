"""The run file: the data of one run for all programs. See api/run-file/run.schema.json."""

from dataclasses import dataclass
from pathlib import Path
from typing import Literal

import msgspec

# Where a part can start and end its way.
type EndPlaceType = Literal["waiting", "storage", "bay"]
type PlaceType = Literal["waiting", "bay", "reject", "machine", "dock", "storage", "transfer"]
type Shape = Literal["plate", "block", "tube"]
type Material = Literal["aluminum", "steel", "plastic"]


@dataclass(frozen=True, slots=True)
class Device:
    """What all devices have. Only the plugin of the scheduler reads the address and the settings.

    A new vendor needs a new plugin, and no change here.
    """

    name: str
    area: str
    plugin: str
    vendor: str
    model: str
    address: str
    settings: dict[str, object]
    # The part types that the device can do.
    accepted_types: tuple[str, ...]


@dataclass(frozen=True, slots=True)
class Arm(Device):
    """An arm, and the position of its base on the floor."""

    x: float
    y: float


@dataclass(frozen=True, slots=True)
class Machine(Device):
    """A machine. Its place for a part has the same name."""

    type: str


@dataclass(frozen=True, slots=True)
class Cell:
    """A cell of a storage rack. The lowest row is 1, and the left column is 1."""

    place: str
    row: int
    column: int


@dataclass(frozen=True, slots=True)
class StorageRobot(Device):
    """A storage robot with its rack. x and y are the middle of the lane where it drives.

    It moves the parts between the cells and two transfer places, where it meets the arm.
    """

    x: float
    y: float
    # The direction from the transfer places to the cells, in radians.
    turn: float
    # The transfer places for the parts that go into the rack, and for those that come out.
    incoming: str
    outgoing: str
    cells: tuple[Cell, ...]
    # The time of one move between a cell and a transfer place, in seconds.
    planned_move: float

    @property
    def places(self) -> tuple[str, ...]:
        """The names of all places that the robot can reach."""
        return (self.incoming, self.outgoing, *(cell.place for cell in self.cells))


@dataclass(frozen=True, slots=True)
class Place:
    """A place for one part. z is the height of the surface, and turn is in radians.

    Parts come into the factory and leave it at a bay place. A part that is not good any more goes
    to a reject place. The place at a dock is the tray of the vehicle that stands there. A storage
    place is a cell, and an arm and a storage robot share a transfer place.
    """

    name: str
    area: str
    type: PlaceType
    x: float
    y: float
    z: float
    turn: float


@dataclass(frozen=True, slots=True)
class Program:
    """A process program of a machine type, and its time in seconds."""

    machine_type: str
    number: int
    duration: float


@dataclass(frozen=True, slots=True)
class TimeLimit:
    """How long a part can wait between processes on two machine types, in seconds.

    The scheduler tries to keep the planned time. After the maximum time, the part is not good.
    """

    after: str
    before: str
    planned: float
    maximum: float


@dataclass(frozen=True, slots=True)
class Step:
    """One process of a part."""

    machine_type: str
    program: int


@dataclass(frozen=True, slots=True)
class Part:
    """A part, and its way through the factory. The fingers hold the width."""

    name: str
    type: str
    shape: Shape
    length: float
    width: float
    height: float
    material: Material
    mass: float
    start: str
    steps: tuple[Step, ...]
    end_type: EndPlaceType
    # The time since the start of the first plan. None is for a part that is there at the start.
    arrival: float | None
    # Nobody uses the part before a person releases it.
    is_spare: bool = False


@dataclass(frozen=True, slots=True)
class FleetManager:
    """The program that selects the vehicles. The scheduler has a plugin for it."""

    name: str
    plugin: str
    vendor: str
    model: str
    address: str
    settings: dict[str, object]


@dataclass(frozen=True, slots=True)
class Vehicle:
    """A vehicle with one tray, and the dock where it is at the start.

    Only the fleet manager speaks to it.
    """

    name: str
    vendor: str
    model: str
    start: str


@dataclass(frozen=True, slots=True)
class Dock:
    """The way into a dock.

    A vehicle turns at the approach point and drives straight into the dock. The place with the same
    name has the position of the dock.
    """

    name: str
    approach_x: float
    approach_y: float


@dataclass(frozen=True, slots=True)
class VehicleTrip:
    """The planned time of a trip: a fixed part, and a part for each metre. In seconds."""

    fixed: float
    per_meter: float

    def duration(self, length: float) -> float:
        """Return the planned time for a trip with this length."""
        return self.fixed + self.per_meter * length


@dataclass(frozen=True, slots=True)
class VehicleSize:
    """The outline of a vehicle, and the free space around it when it drives. In metres."""

    length: float
    width: float
    clearance: float


@dataclass(frozen=True, slots=True)
class PlannedTransport:
    """How long a vehicle needs from one area to a different one, in seconds."""

    start_area: str
    end_area: str
    duration: float


@dataclass(frozen=True, slots=True)
class Fleet:
    """The vehicles, and all that is necessary to move them."""

    manager: FleetManager
    vehicles: tuple[Vehicle, ...]
    vehicle_size: VehicleSize
    docks: tuple[Dock, ...]
    planned_trip: VehicleTrip
    planned_transports: tuple[PlannedTransport, ...]


@dataclass(frozen=True, slots=True)
class Obstacle:
    """The area of an object on the floor, as a polygon. The corners go counterclockwise."""

    name: str
    corners: tuple[tuple[float, float], ...]


@dataclass(frozen=True, slots=True)
class RunFile:
    """The data of one run.

    The version, the seed and the texts of the two input files are sufficient to do the run again.
    """

    run: str
    version: str
    seed: int
    factory_file: str
    products_file: str
    scenario_file: str
    factory: str
    scenario: str
    planned_arm_move: float
    longest_delay: float
    arms: tuple[Arm, ...]
    machines: tuple[Machine, ...]
    # A factory without a storage rack has none.
    storage_robots: tuple[StorageRobot, ...]
    places: tuple[Place, ...]
    programs: tuple[Program, ...]
    time_limits: tuple[TimeLimit, ...]
    parts: tuple[Part, ...]
    # The vehicles drive around these objects.
    obstacles: tuple[Obstacle, ...]
    # A factory without vehicles has none.
    fleet: Fleet | None

    @property
    def vehicles(self) -> tuple[Vehicle, ...]:
        """All vehicles. A factory can have none."""
        return self.fleet.vehicles if self.fleet else ()

    def to_json(self) -> str:
        """Return the text of the file."""
        return msgspec.json.format(msgspec.json.encode(self), indent=2).decode() + "\n"


@dataclass(frozen=True, slots=True)
class RunFileError:
    """Why a run file cannot be read."""

    reason: str


def parse_run_file(text: str) -> RunFile | RunFileError:
    """Check the text of a run file."""
    try:
        return msgspec.json.decode(text, type=RunFile)
    except msgspec.DecodeError as error:
        return RunFileError(str(error))


def read_run_file(path: Path) -> RunFile | RunFileError:
    """Read and check a run file."""
    try:
        text = path.read_text(encoding="utf-8")
    except OSError as error:
        return RunFileError(str(error))
    return parse_run_file(text)
