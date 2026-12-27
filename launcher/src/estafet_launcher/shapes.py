"""The shapes of the objects in the 3D world, in the SDF format."""

# How much friction a surface has where parts stand.
TABLE_FRICTION = 0.8

GRAY = "0.30 0.30 0.33"
DARK = "0.08 0.08 0.09"

type Size = tuple[float, float, float]


def sphere(radius: float) -> str:
    """Return a ball around its center."""
    return f"<sphere><radius>{radius:g}</radius></sphere>"


def box(size: Size) -> str:
    """Return a box around its center."""
    return f"<box><size>{size[0]:g} {size[1]:g} {size[2]:g}</size></box>"


def cylinder(radius: float, length: float) -> str:
    """Return a cylinder around its center. It stands up."""
    return f"<cylinder><radius>{radius:g}</radius><length>{length:g}</length></cylinder>"


def visual(name: str, geometry: str, color: str, pose: str = "0 0 0 0 0 0") -> str:
    """Return a shape that people see, and that nothing touches."""
    return (
        f"<visual name='{name}_visual'><pose>{pose}</pose><geometry>{geometry}</geometry>"
        f"<material><ambient>{color} 1</ambient><diffuse>{color} 1</diffuse>"
        "<specular>0.2 0.2 0.2 1</specular></material></visual>"
    )


def contact(name: str, geometry: str, pose: str = "0 0 0 0 0 0", friction: float = 0.8) -> str:
    """Return a shape that other objects touch, and that nobody sees."""
    return (
        f"<collision name='{name}_collision'><pose>{pose}</pose><geometry>{geometry}</geometry>"
        f"<surface><friction><ode><mu>{friction:g}</mu><mu2>{friction:g}</mu2></ode></friction>"
        "</surface></collision>"
    )


def solid(
    name: str, geometry: str, color: str, pose: str = "0 0 0 0 0 0", friction: float = 0.8
) -> str:
    """Return a shape that people see and that other objects touch."""
    return contact(name, geometry, pose, friction) + visual(name, geometry, color, pose)


def fixed_model(name: str, pose: str, content: str) -> str:
    """Return an object that never moves."""
    return (
        f"<model name='{name}'><static>true</static><pose>{pose}</pose>"
        f"<link name='body'>{content}</link></model>"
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
