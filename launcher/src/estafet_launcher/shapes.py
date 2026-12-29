"""The shapes of the objects in the 3D world, in the SDF format."""

from collections.abc import Iterable
from dataclasses import dataclass

# How much friction a surface has where parts stand.
TABLE_FRICTION = 0.8

GRAY = "0.30 0.30 0.33"
DARK = "0.08 0.08 0.09"

# The pose of a shape at the origin of its object, with no turn.
ORIGIN = "0 0 0 0 0 0"

type Size = tuple[float, float, float]


@dataclass(frozen=True, slots=True)
class Shapes:
    """The shapes of one object: those that people see, and those that other objects touch."""

    seen: str = ""
    touched: str = ""

    def __add__(self, other: Shapes) -> Shapes:
        """Return the shapes of both."""
        return Shapes(self.seen + other.seen, self.touched + other.touched)

    def __str__(self) -> str:
        """Return the text for the SDF file."""
        return self.touched + self.seen


def together(shapes: Iterable[Shapes]) -> Shapes:
    """Return all shapes as the shapes of one object."""
    return sum(shapes, Shapes())


def sphere(radius: float) -> str:
    """Return a ball around its center."""
    return f"<sphere><radius>{radius:g}</radius></sphere>"


def box(size: Size) -> str:
    """Return a box around its center."""
    return f"<box><size>{size[0]:g} {size[1]:g} {size[2]:g}</size></box>"


def cylinder(radius: float, length: float) -> str:
    """Return a cylinder around its center. It stands up."""
    return f"<cylinder><radius>{radius:g}</radius><length>{length:g}</length></cylinder>"


def mesh(uri: str) -> str:
    """Return the shape in a file. Its origin is the origin of the object."""
    return f"<mesh><uri>{uri}</uri></mesh>"


def visual(name: str, geometry: str, color: str | None, pose: str = ORIGIN) -> Shapes:
    """Return a shape that people see, and that nothing touches.

    Without a color, the shape has the colors of its file.
    """
    material = (
        ""
        if color is None
        else f"<material><ambient>{color} 1</ambient><diffuse>{color} 1</diffuse>"
        "<specular>0.2 0.2 0.2 1</specular></material>"
    )
    return Shapes(
        seen=f"<visual name='{name}_visual'><pose>{pose}</pose><geometry>{geometry}</geometry>"
        f"{material}</visual>"
    )


def contact(name: str, geometry: str, pose: str = ORIGIN, friction: float = 0.8) -> Shapes:
    """Return a shape that other objects touch, and that nobody sees."""
    return Shapes(
        touched=f"<collision name='{name}_collision'><pose>{pose}</pose>"
        f"<geometry>{geometry}</geometry>"
        f"<surface><friction><ode><mu>{friction:g}</mu><mu2>{friction:g}</mu2></ode></friction>"
        "</surface></collision>"
    )


def solid(
    name: str, geometry: str, color: str, pose: str = ORIGIN, friction: float = 0.8
) -> Shapes:
    """Return a shape that people see and that other objects touch."""
    return contact(name, geometry, pose, friction) + visual(name, geometry, color, pose)


def fixed_model(name: str, pose: str, shapes: Shapes, more: str = "") -> str:
    """Return an object that never moves. It can have more than its body: links and systems."""
    return (
        f"<model name='{name}'><static>true</static><pose>{pose}</pose>"
        f"<link name='body'>{shapes}</link>{more}</model>"
    )


def inertia(mass: float, size: Size) -> str:
    """Return the mass of a box, and how difficult it is to turn it."""
    x, y, z = (length * length for length in size)
    return (
        f"<inertial><mass>{mass:g}</mass><inertia><ixx>{mass * (y + z) / 12:.6g}</ixx>"
        f"<iyy>{mass * (x + z) / 12:.6g}</iyy><izz>{mass * (x + y) / 12:.6g}</izz>"
        "</inertia></inertial>"
    )


def system(file: str, name: str, content: str = "") -> str:
    """Return a part of Gazebo that moves or measures something."""
    return (
        f"<plugin filename='gz-sim-{file}-system' name='gz::sim::systems::{name}'>"
        f"{content}</plugin>"
    )
