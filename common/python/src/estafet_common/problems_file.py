"""The problems file: what goes wrong in a run. See api/problems-file/problems.schema.json."""

from dataclasses import dataclass
from pathlib import Path

import msgspec


@dataclass(frozen=True, slots=True)
class Problem:
    """What goes wrong in one step of a part. The first step has the number 1."""

    part: str
    step: int
    extra_seconds: float
    rejected: bool


@dataclass(frozen=True, slots=True)
class ProblemsFile:
    """All problems of one run."""

    problems: tuple[Problem, ...]

    def to_json(self) -> str:
        """Return the text of the file."""
        return msgspec.json.format(msgspec.json.encode(self), indent=2).decode() + "\n"


@dataclass(frozen=True, slots=True)
class ProblemsFileError:
    """Why a problems file cannot be read."""

    reason: str


def read_problems_file(path: Path) -> ProblemsFile | ProblemsFileError:
    """Read and check a problems file."""
    try:
        return msgspec.json.decode(path.read_text(encoding="utf-8"), type=ProblemsFile)
    except (OSError, msgspec.DecodeError) as error:
        return ProblemsFileError(f"The file {path.name} cannot be read: {error}")
