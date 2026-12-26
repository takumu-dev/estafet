"""The run file: the data of one run for all programs. See api/run-file/run.schema.json."""

from dataclasses import dataclass
from pathlib import Path
from typing import Literal

import msgspec

type ArmApi = Literal["grpc"]
type MachineType = Literal["inspection"]
type WaitingType = Literal["waiting"]
type PlaceType = Literal["waiting", "machine"]
type Shape = Literal["plate", "block", "tube"]
type Material = Literal["aluminum", "steel", "plastic"]


@dataclass(frozen=True, slots=True)
class Arm:
    """An arm, and the position of its base on the floor."""

    name: str
    area: str
    api: ArmApi
    x: float
    y: float


@dataclass(frozen=True, slots=True)
class Machine:
    """A machine. Its place for a part has the same name."""

    name: str
    area: str
    type: MachineType


@dataclass(frozen=True, slots=True)
class Place:
    """A place for one part. z is the height of the surface, and turn is in radians."""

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

    machine_type: MachineType
    number: int
    duration: float


@dataclass(frozen=True, slots=True)
class Step:
    """One process of a part."""

    machine_type: MachineType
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
    end_type: WaitingType


@dataclass(frozen=True, slots=True)
class RunFile:
    """The data of one run.

    The version, the seed and the texts of the two input files are sufficient to do the run again.
    """

    run: str
    version: str
    seed: int
    factory_file: str
    scenario_file: str
    factory: str
    scenario: str
    planned_arm_move: float
    arms: tuple[Arm, ...]
    machines: tuple[Machine, ...]
    places: tuple[Place, ...]
    programs: tuple[Program, ...]
    parts: tuple[Part, ...]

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
