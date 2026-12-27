"""How each type of machine looks in the 3D world, and how much floor it needs."""

import math
from collections.abc import Callable, Mapping
from dataclasses import dataclass
from types import MappingProxyType

from estafet_common.run_file import Place

from estafet_launcher.shapes import (
    DARK,
    GRAY,
    TABLE_FRICTION,
    box,
    cylinder,
    fixed_model,
    solid,
    visual,
)

# From the place for the part to the front side, where the arm comes in.
_FRONT = 0.2

_PURPLE = "0.52 0.34 0.62"
_GLASS = "0.35 0.75 0.95"
_WHITE = "0.86 0.88 0.90"
_TEAL = "0.10 0.45 0.50"
_GREEN = "0.20 0.80 0.35"


@dataclass(frozen=True, slots=True)
class MachineModel:
    """A machine around one place for a part.

    In the model, the place is at the origin of x and y, and the front side points to the negative
    y. The arm swings over the front half, so nothing is there above the table.
    """

    width: float
    depth: float
    # Returns the table with this width, depth and height, and all shapes on it.
    shapes: Callable[[float, float, float], str]

    @property
    def offset(self) -> float:
        """How far the center of the machine is behind the place."""
        return self.depth / 2 - _FRONT

    def in_place(self, place: Place) -> str:
        """Return the machine at its position in the factory."""
        pose = f"{place.x:g} {place.y:g} 0 0 0 {place.turn - math.pi / 2:g}"
        return fixed_model(place.name, pose, self.shapes(self.width, self.depth, place.z))


def _table(width: float, depth: float, height: float, color: str) -> str:
    """Return the table under the place, from the floor to the surface."""
    middle = depth / 2 - _FRONT
    pose = f"0 {middle:g} {height / 2:g} 0 0 0"
    return solid("table", box((width, depth, height)), color, pose, TABLE_FRICTION)


def _inspection(width: float, depth: float, height: float) -> str:
    """Return a table with a camera above the place."""
    return (
        _table(width, depth, height, _PURPLE)
        + visual("mark", box((0.09, 0.16, 0.002)), GRAY, f"0 0 {height:g} 0 0 0")
        + solid("column", box((0.12, 0.10, 0.90)), GRAY, f"0 0.28 {height + 0.45:g} 0 0 0")
        + solid("beam", box((0.08, 0.32, 0.06)), GRAY, f"0 0.12 {height + 0.87:g} 0 0 0")
        + solid("camera", cylinder(0.05, 0.12), DARK, f"0 0 {height + 0.78:g} 0 0 0")
        + visual("lens", cylinder(0.035, 0.01), _GLASS, f"0 0 {height + 0.717:g} 0 0 0")
    )


def _cnc(width: float, depth: float, height: float) -> str:
    """Return a milling machine: a cabin behind the place, and a spindle above it."""
    slots = "".join(
        visual(f"slot_{index}", box((0.36, 0.012, 0.004)), DARK, f"0 {y:g} {height:g} 0 0 0")
        for index, y in enumerate((-0.1, -0.05, 0.0, 0.05, 0.1))
    )
    walls = "".join(
        solid(
            f"{side}_wall", box((0.04, 0.32, 1.05)), _WHITE, f"{x:g} 0.34 {height + 0.525:g} 0 0 0"
        )
        for side, x in (("left", -0.30), ("right", 0.30))
    )
    return (
        _table(width, depth, height, _WHITE)
        + visual(
            "stripe",
            box((width + 0.002, depth + 0.002, 0.06)),
            _TEAL,
            f"0 0.15 {height - 0.08:g} 0 0 0",
        )
        + visual("mark", box((0.40, 0.26, 0.002)), GRAY, f"0 0 {height:g} 0 0 0")
        + slots
        + walls
        + solid("back", box((0.64, 0.04, 1.05)), _WHITE, f"0 0.48 {height + 0.525:g} 0 0 0")
        + solid("roof", box((0.64, 0.32, 0.05)), _TEAL, f"0 0.34 {height + 1.075:g} 0 0 0")
        + solid("column", box((0.24, 0.12, 1.05)), GRAY, f"0 0.40 {height + 0.525:g} 0 0 0")
        + solid("head", box((0.16, 0.42, 0.22)), _TEAL, f"0 0.13 {height + 0.91:g} 0 0 0")
        + solid("spindle", cylinder(0.045, 0.06), GRAY, f"0 0 {height + 0.77:g} 0 0 0")
        + visual("cutter", cylinder(0.01, 0.04), DARK, f"0 0 {height + 0.72:g} 0 0 0")
        + solid("panel", box((0.16, 0.03, 0.22)), DARK, f"0.21 0.19 {height + 0.75:g} 0 0 0")
        + visual("screen", box((0.13, 0.002, 0.12)), _GLASS, f"0.21 0.174 {height + 0.78:g} 0 0 0")
        + visual("lamp", cylinder(0.025, 0.10), _GREEN, f"-0.26 0.24 {height + 1.15:g} 0 0 0")
    )


# The machine type in the factory file selects the model.
MACHINE_MODELS: Mapping[str, MachineModel] = MappingProxyType(
    {
        "cnc": MachineModel(width=0.64, depth=0.70, shapes=_cnc),
        "inspection": MachineModel(width=0.5, depth=0.55, shapes=_inspection),
    }
)
