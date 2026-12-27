"""Finds the detailed model of an object. It is only for the eyes, and the solid shapes stay simple.

Each folder in models/ has the look of one object. A file has the name of the part that it shows,
for example body.glb.
"""

import re
from dataclasses import dataclass
from pathlib import Path

from estafet_launcher.shapes import ORIGIN, Shapes, mesh, visual

# The image of the 3D world has a copy of models/ here.
_FOLDER_OF_THE_WORLD = "/opt/estafet-models"


@dataclass(frozen=True, slots=True)
class DetailedModel:
    """How the parts of one object look."""

    folder: str
    # The names of the parts with a detailed look.
    parts: frozenset[str]

    def look(
        self,
        part: str,
        simple: Shapes,
        color: str | None = None,
        origin: str = ORIGIN,
        name: str | None = None,
    ) -> Shapes:
        """Return the shapes of a part with its detailed look. Without one, they do not change.

        With a color, the full part has this color. If not, it has the colors of its file. All files
        of a model can have the same origin, so `origin` is the pose of this point in the part.
        A part that is there more than one time needs a different `name` each time.
        """
        if part not in self.parts:
            return simple
        file = mesh(f"file://{_FOLDER_OF_THE_WORLD}/{self.folder}/{part}.glb")
        return Shapes(touched=simple.touched, seen=visual(name or part, file, color, origin).seen)


@dataclass(frozen=True, slots=True)
class DetailedModels:
    """All detailed models in one folder."""

    folder: Path

    def of(self, vendor: str, model: str) -> DetailedModel:
        """Return the model of a product."""
        return self.named(re.sub(r"[^a-z0-9]+", "-", f"{vendor} {model}".lower()))

    def named(self, name: str) -> DetailedModel:
        """Return the model in the folder with this name. It has no parts when nobody made one."""
        files = (self.folder / name).glob("*.glb")
        return DetailedModel(name, frozenset(file.stem for file in files))
