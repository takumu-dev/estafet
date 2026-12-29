"""The folder with the factory files. A name from a web page can never leave it."""

import os
import re
import tempfile
from dataclasses import dataclass
from pathlib import Path

from estafet_launcher.input_files import FileProblems, read_factory_contents

STANDARD_FACTORY = "standard"
"""The factory that nobody can change."""

# The name of a factory in the schema of the factory file. It cannot contain a path.
_NAME = re.compile(r"[a-z][a-z0-9-]{0,39}")
_PERMISSIONS = 0o644


@dataclass(frozen=True, slots=True)
class NotSaved:
    """Why a factory was not saved, in one sentence."""

    reason: str


class FactoryFolder:
    """Reads and writes factory files."""

    def __init__(self, folder: Path, api_folder: Path) -> None:
        """Use a folder that exists."""
        self._folder = folder
        self._api_folder = api_folder

    def names(self) -> list[str]:
        """Return the names of all factories."""
        files = (path.stem for path in self._folder.glob("*.yaml") if path.is_file())
        return sorted(name for name in files if _NAME.fullmatch(name))

    def read(self, name: str) -> dict[str, object] | FileProblems | None:
        """Return the contents of a factory, or None when there is no such factory."""
        if name not in self.names():
            return None
        return read_factory_contents(self._folder / f"{name}.yaml", self._api_folder)

    def refusal(self, name: str) -> NotSaved | None:
        """Return why no factory with this name can be saved, or None if it can."""
        if not _NAME.fullmatch(name):
            return NotSaved(
                "The name of a factory has only small letters, digits and hyphens. It starts with "
                "a letter, and it has not more than 40 characters."
            )
        if name == STANDARD_FACTORY:
            return NotSaved("Nobody can change the standard factory. Save a copy of it.")
        return None

    def write(self, name: str, text: str, *, is_new: bool) -> NotSaved | None:
        """Write the text of a factory file. A stop of the program never leaves a half file."""
        if refusal := self.refusal(name):
            return refusal
        path = self._folder / f"{name}.yaml"
        try:
            self._replace(path, text, is_new=is_new)
        except FileExistsError:
            return NotSaved(f"There is already a factory with the name {name}.")
        except OSError as error:
            return NotSaved(f"The file {path.name} cannot be written: {error.strerror}.")
        return None

    def _replace(self, path: Path, text: str, *, is_new: bool) -> None:
        with tempfile.NamedTemporaryFile(
            "w", encoding="utf-8", dir=self._folder, prefix=".", suffix=".tmp", delete=False
        ) as file:
            complete = Path(file.name)
            try:
                file.write(text)
                file.flush()
                os.fsync(file.fileno())
                complete.chmod(_PERMISSIONS)
                if is_new:
                    # Unlike a new name, a link never replaces a file.
                    path.hardlink_to(complete)
                else:
                    complete.replace(path)
            finally:
                complete.unlink(missing_ok=True)
