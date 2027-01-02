"""The folder with the factory files. A name from a web page can never leave it."""

import hashlib
import os
import re
import tempfile
import threading
from dataclasses import dataclass
from pathlib import Path

from estafet_launcher.input_files import FileProblems, read_factory_contents

READ_ONLY_FACTORY = "small"
"""The factory of the scenarios. Nobody can change it in the editor."""

# The name of a factory in the schema of the factory file. It cannot contain a path.
_NAME = re.compile(r"[a-z][a-z0-9-]{0,39}")
_PERMISSIONS = 0o644


@dataclass(frozen=True, slots=True)
class NotSaved:
    """Why a factory was not saved, in one sentence."""

    reason: str


@dataclass(frozen=True, slots=True)
class FactoryFile:
    """What is in a factory file, and which revision of the file it is."""

    revision: str
    content: dict[str, object] | FileProblems


def _revision_of(content: bytes) -> str:
    return hashlib.sha256(content).hexdigest()


def _revision(path: Path) -> str | None:
    """Return the revision of a file, or None when nobody can read it."""
    try:
        return _revision_of(path.read_bytes())
    except OSError:
        return None


class FactoryFolder:
    """Reads and writes factory files."""

    def __init__(self, folder: Path, api_folder: Path) -> None:
        """Use a folder that exists."""
        self._folder = folder
        self._api_folder = api_folder
        # Two pages can save at the same time.
        self._lock = threading.Lock()

    def names(self) -> list[str]:
        """Return the names of all factories."""
        files = (path.stem for path in self._folder.glob("*.yaml") if path.is_file())
        return sorted(name for name in files if _NAME.fullmatch(name))

    def read(self, name: str) -> FactoryFile | None:
        """Return a factory, or None when there is no such factory."""
        if name not in self.names():
            return None
        path = self._folder / f"{name}.yaml"
        # When the file changes between the two steps, the revision is the old one, and no page can
        # save the contents over the new file.
        revision = _revision(path)
        if revision is None:
            return None
        return FactoryFile(revision, read_factory_contents(path, self._api_folder))

    def refusal(self, name: str) -> NotSaved | None:
        """Return why no factory with this name can be saved, or None if it can."""
        if not _NAME.fullmatch(name):
            return NotSaved(
                "The name of a factory has only small letters, digits and hyphens. It starts with "
                "a letter, and it has not more than 40 characters."
            )
        if name == READ_ONLY_FACTORY:
            return NotSaved(f"Nobody can change the factory {name} here. Save a copy of it.")
        return None

    def write(self, name: str, text: str, revision: str | None) -> NotSaved | str:
        """Write the text of a factory file, and return its new revision.

        Without a revision, the factory is new. In other cases, the file must still have the
        revision. A stop of the program never leaves a half file.
        """
        if refusal := self.refusal(name):
            return refusal
        path = self._folder / f"{name}.yaml"
        new = _revision_of(text.encode())
        with self._lock:
            # A page that did not get the answer to its save sends the same save again.
            if _revision(path) == new:
                return new
            if revision is not None and _revision(path) != revision:
                return NotSaved(
                    f"The file {path.name} is not the one that you opened, because a different "
                    "program or page changed or removed it. Make a copy to keep your changes."
                )
            try:
                self._replace(path, text, is_new=revision is None)
            except FileExistsError:
                return NotSaved(f"There is already a factory with the name {name}.")
            except OSError as error:
                return NotSaved(f"The file {path.name} cannot be written: {error.strerror}.")
        return new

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
