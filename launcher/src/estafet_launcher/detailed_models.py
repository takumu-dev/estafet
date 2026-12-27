"""Finds the detailed model of a device. It is only for the eyes, and the solid shapes stay simple.

Each folder in models/ has the look of one product. A file has the name of the part that it shows,
for example body.glb.
"""

import re
from dataclasses import dataclass
from pathlib import Path

from estafet_launcher.shapes import Shapes, mesh, visual

# The image of the 3D world has a copy of models/ here.
_FOLDER_OF_THE_WORLD = "/opt/estafet-models"


@dataclass(frozen=True, slots=True)
class DetailedModel:
    """How the parts of one product look."""

    folder: str
    # The names of the parts with a detailed look.
    parts: frozenset[str]

    def look(self, part: str, simple: Shapes, color: str | None = None) -> Shapes:
        """Return the shapes of a part with its detailed look. Without one, they do not change.

        With a color, the full part has this color. If not, it has the colors of its file.
        """
        if part not in self.parts:
            return simple
        file = mesh(f"file://{_FOLDER_OF_THE_WORLD}/{self.folder}/{part}.glb")
        return Shapes(touched=simple.touched, seen=visual(part, file, color).seen)


@dataclass(frozen=True, slots=True)
class DetailedModels:
    """All detailed models in one folder."""

    folder: Path

    def of(self, vendor: str, model: str) -> DetailedModel:
        """Return the model of a product. It has no parts when nobody made one."""
        name = re.sub(r"[^a-z0-9]+", "-", f"{vendor} {model}".lower())
        files = (self.folder / name).glob("*.glb")
        return DetailedModel(name, frozenset(file.stem for file in files))
