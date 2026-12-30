"""How each type of machine looks in the 3D world, and how much floor it needs."""

import math
from collections.abc import Callable, Mapping, Sequence
from dataclasses import dataclass
from types import MappingProxyType

from estafet_common.machine_movements import MovingPart
from estafet_common.run_file import Place

from estafet_launcher.detailed_models import DetailedModel
from estafet_launcher.part_locks import PartLocks
from estafet_launcher.shapes import (
    DARK,
    GRAY,
    TABLE_FRICTION,
    Shapes,
    box,
    cylinder,
    fixed_model,
    inertia,
    solid,
    system,
    together,
    visual,
)

# From the place for the part to the front side, where the arm comes in.
_FRONT = 0.2

_PURPLE = "0.52 0.34 0.62"
_GLASS = "0.35 0.75 0.95"
_WHITE = "0.86 0.88 0.90"
_TEAL = "0.10 0.45 0.50"
_STEEL = "0.70 0.73 0.76"
_MAGENTA = "0.70 0.10 0.38"
# The signal light has this color until the world program sets the first one.
_LIGHT_IS_OFF = "0.45 0.45 0.45"


@dataclass(frozen=True, slots=True)
class MachineModel:
    """A machine around one place for a part.

    In the model, the place is at the origin of x and y, and the front side points to the negative
    y. The arm swings over the front half, so all that is there above the table is higher than the
    arm. A moving part goes lower only while the machine works.
    """

    width: float
    depth: float
    # Returns the table with this width, depth and height, and all shapes on it that do not move.
    shapes: Callable[[float, float, float], Shapes]
    # For each part in MACHINE_MOVEMENTS, returns its shapes in the start position, for a table with
    # this height. They are only for the eyes, so a moving part cannot push anything.
    moving_shapes: Mapping[str, Callable[[float], Shapes]]
    # Where the signal light stands: x, y, and the height above the table.
    light: tuple[float, float, float]

    @property
    def offset(self) -> float:
        """How far the center of the machine is behind the place."""
        return self.depth / 2 - _FRONT

    def in_place(
        self,
        place: Place,
        moving_parts: Sequence[MovingPart],
        locks: PartLocks,
        detailed: DetailedModel,
    ) -> str:
        """Return the machine at its position in the factory, with its moving parts."""
        pose = f"{place.x:g} {place.y:g} 0 0 0 {place.turn - math.pi / 2:g}"
        simple_body = self.shapes(self.width, self.depth, place.z) + self._light_foot(place.z)
        body = detailed.look("body", simple_body) + detailed.look(
            # The world program finds the light by its name, and sets its color.
            "light",
            self._light(place.z),
            _LIGHT_IS_OFF,
        )
        machine = fixed_model(place.name, pose, body, locks.of(place.name))
        if not moving_parts:
            return machine
        carriers = ["world", *(part.name for part in moving_parts[:-1])]
        # A fixed model has no joints, so the moving parts are a second model.
        return (
            machine
            + f"<model name='{place.name}-moving-parts'><pose>{pose}</pose>"
            + "".join(
                _on_joint(
                    part, carrier, detailed.look(part.name, self.moving_shapes[part.name](place.z))
                )
                + _motor(place.name, part)
                for part, carrier in zip(moving_parts, carriers, strict=True)
            )
            + "</model>"
        )

    def _light_foot(self, table: float) -> Shapes:
        x, y, z = self.light
        return visual(
            "light_foot", cylinder(0.02, 0.04), DARK, f"{x:g} {y:g} {table + z + 0.02:g} 0 0 0"
        )

    def _light(self, table: float) -> Shapes:
        x, y, z = self.light
        pose = f"{x:g} {y:g} {table + z + 0.095:g} 0 0 0"
        return visual("light", cylinder(0.035, 0.11), _LIGHT_IS_OFF, pose)


def _on_joint(part: MovingPart, carrier: str, shapes: Shapes) -> str:
    """Return a part on a joint. The origin of each part is the origin of the machine."""
    x, y, z = part.axis
    return (
        # Nothing touches the part, so its mass has no effect.
        f"<link name='{part.name}'><gravity>false</gravity>{inertia(1, (0.1, 0.1, 0.1))}{shapes}"
        f"</link><joint name='{part.name}_joint' type='{part.joint}'>"
        f"<parent>{carrier}</parent><child>{part.name}</child>"
        f"<axis><xyz>{x} {y} {z}</xyz></axis></joint>"
    )


def _motor(machine: str, part: MovingPart) -> str:
    """Return a motor that brings the part to each target with a constant speed."""
    return system(
        "joint-position-controller",
        "JointPositionController",
        f"<joint_name>{part.name}_joint</joint_name><topic>/{machine}/{part.name}</topic>"
        f"<use_velocity_commands>true</use_velocity_commands><cmd_max>{part.speed:g}</cmd_max>",
    )


def _table(width: float, depth: float, height: float, color: str) -> Shapes:
    """Return the table under the place, from the floor to the surface."""
    middle = depth / 2 - _FRONT
    pose = f"0 {middle:g} {height / 2:g} 0 0 0"
    return solid("table", box((width, depth, height)), color, pose, TABLE_FRICTION)


def _inspection(width: float, depth: float, height: float) -> Shapes:
    """Return a table with two rails above the place. A measuring head hangs between them."""
    rails = together(
        solid(f"{side}_rail", box((0.025, 0.38, 0.06)), GRAY, f"{x:g} 0.09 {height + 0.87:g} 0 0 0")
        for side, x in (("left", -0.0375), ("right", 0.0375))
    )
    return (
        _table(width, depth, height, _PURPLE)
        + visual("mark", box((0.09, 0.16, 0.002)), GRAY, f"0 0 {height:g} 0 0 0")
        + solid("column", box((0.12, 0.10, 0.90)), GRAY, f"0 0.28 {height + 0.45:g} 0 0 0")
        + rails
    )


def _inspection_carriage(height: float) -> Shapes:
    return visual("carriage", box((0.13, 0.09, 0.09)), _PURPLE, f"0 0 {height + 0.875:g} 0 0 0")


def _inspection_probe(height: float) -> Shapes:
    """Return a camera on a long rod."""
    return (
        visual("rod", cylinder(0.015, 0.60), _WHITE, f"0 0 {height + 1.12:g} 0 0 0")
        + visual("camera", cylinder(0.05, 0.10), DARK, f"0 0 {height + 0.77:g} 0 0 0")
        + visual("lens", cylinder(0.035, 0.01), _GLASS, f"0 0 {height + 0.717:g} 0 0 0")
    )


def _cnc(width: float, depth: float, height: float) -> Shapes:
    """Return a milling machine: a cabin behind the place, and a column that carries the head."""
    slots = together(
        visual(f"slot_{index}", box((0.36, 0.012, 0.004)), DARK, f"0 {y:g} {height:g} 0 0 0")
        for index, y in enumerate((-0.1, -0.05, 0.0, 0.05, 0.1))
    )
    walls = together(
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
        + solid("panel", box((0.16, 0.03, 0.22)), DARK, f"0.21 0.19 {height + 0.75:g} 0 0 0")
        + visual("screen", box((0.13, 0.002, 0.12)), _GLASS, f"0.21 0.174 {height + 0.78:g} 0 0 0")
    )


def _cnc_head(height: float) -> Shapes:
    return visual("head", box((0.16, 0.42, 0.20)), _TEAL, f"0 0.13 {height + 0.93:g} 0 0 0")


def _cnc_carriage(height: float) -> Shapes:
    return visual("carriage", box((0.13, 0.14, 0.03)), DARK, f"0 0 {height + 0.815:g} 0 0 0")


def _cnc_tool(height: float) -> Shapes:
    """Return a spindle and a cutter. They are not round, so that people see how they turn."""
    return (
        visual("spindle", box((0.07, 0.07, 0.055)), GRAY, f"0 0 {height + 0.7725:g} 0 0 0")
        + visual(
            "spindle_mark", box((0.02, 0.002, 0.055)), _WHITE, f"0 -0.036 {height + 0.7725:g} 0 0 0"
        )
        + visual("cutter", box((0.028, 0.008, 0.045)), DARK, f"0 0 {height + 0.7225:g} 0 0 0")
    )


def _wash(width: float, depth: float, height: float) -> Shapes:
    """Return a grid above a basin, two water tanks behind it, and a beam that carries the head."""
    grid = together(
        visual(f"slot_{index}", box((0.36, 0.012, 0.004)), DARK, f"0 {y:g} {height:g} 0 0 0")
        for index, y in enumerate((-0.12, -0.09, 0.09, 0.12))
    )
    tanks = together(
        solid(f"{side}_tank", cylinder(0.10, 0.80), _STEEL, f"{x:g} 0.285 {height + 0.40:g} 0 0 0")
        for side, x in (("left", -0.16), ("right", 0.16))
    )
    return (
        _table(width, depth, height, _STEEL)
        + visual("mark", box((0.09, 0.16, 0.002)), GRAY, f"0 0 {height:g} 0 0 0")
        + grid
        + tanks
        + solid("column", box((0.10, 0.10, 1.00)), GRAY, f"0 0.33 {height + 0.50:g} 0 0 0")
        + solid("beam", box((0.14, 0.45, 0.09)), _MAGENTA, f"0 0.155 {height + 0.93:g} 0 0 0")
    )


def _wash_lift(height: float) -> Shapes:
    """Return a pipe with two guide rods, and the motor of the spray arm at their end.

    They are so long that the beam also holds them when the head is down.
    """
    rods = together(
        visual(f"{side}_rod", cylinder(0.0065, 0.77), _STEEL, f"{x:g} 0 {height + 1.225:g} 0 0 0")
        for side, x in (("left", -0.036), ("right", 0.036))
    )
    return (
        visual("pipe", cylinder(0.015, 0.87), _STEEL, f"0 0 {height + 1.225:g} 0 0 0")
        + rods
        + visual("motor", cylinder(0.05, 0.07), _MAGENTA, f"0 0 {height + 0.81:g} 0 0 0")
    )


def _wash_spray_arm(height: float) -> Shapes:
    """Return a bar with nozzles. One end has a different color, so that people see how it turns."""
    nozzles = together(
        visual(f"nozzle_{index}", cylinder(0.008, 0.03), DARK, f"{x:g} 0 {height + 0.725:g} 0 0 0")
        for index, x in enumerate((-0.15, -0.09, -0.03, 0.03, 0.09, 0.15))
    )
    return (
        visual("bar", box((0.34, 0.03, 0.025)), _STEEL, f"0 0 {height + 0.7525:g} 0 0 0")
        + visual("end", box((0.03, 0.034, 0.029)), _MAGENTA, f"0.157 0 {height + 0.7525:g} 0 0 0")
        + nozzles
    )


# The machine type in the factory file selects the model.
MACHINE_MODELS: Mapping[str, MachineModel] = MappingProxyType(
    {
        "cnc": MachineModel(
            width=0.64,
            depth=0.70,
            shapes=_cnc,
            moving_shapes={"head": _cnc_head, "carriage": _cnc_carriage, "tool": _cnc_tool},
            light=(-0.26, 0.24, 1.10),
        ),
        "inspection": MachineModel(
            width=0.5,
            depth=0.55,
            shapes=_inspection,
            moving_shapes={"carriage": _inspection_carriage, "probe": _inspection_probe},
            light=(0, 0.28, 0.90),
        ),
        "wash": MachineModel(
            width=0.56,
            depth=0.6,
            shapes=_wash,
            moving_shapes={"lift": _wash_lift, "spray_arm": _wash_spray_arm},
            light=(0, 0.33, 1.00),
        ),
    }
)
