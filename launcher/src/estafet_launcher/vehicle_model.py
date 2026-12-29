"""How a vehicle looks and moves in the 3D world."""

import math

from estafet_common.run_file import Place
from estafet_common.vehicle_shape import (
    LENGTH,
    TRAY_HEIGHT,
    WHEEL_DISTANCE,
    WHEEL_RADIUS,
    WIDTH,
)

from estafet_launcher.detailed_models import DetailedModel
from estafet_launcher.part_locks import PartLocks
from estafet_launcher.shapes import (
    DARK,
    GRAY,
    TABLE_FRICTION,
    box,
    contact,
    cylinder,
    inertia,
    solid,
    sphere,
    system,
    together,
    visual,
)

_BODY_HEIGHT = 0.18
# The body is this high above the floor.
_GROUND = 0.05
_TRAY_THICKNESS = 0.02
_WHEEL_WIDTH = 0.04
_CASTER_RADIUS = 0.03

_YELLOW = "0.95 0.75 0.10"
_WHITE = "0.86 0.88 0.90"
_GREEN = "0.20 0.80 0.35"


def _body(detailed: DetailedModel) -> str:
    top = _GROUND + _BODY_HEIGHT
    column = TRAY_HEIGHT - _TRAY_THICKNESS - top
    body = (
        # The wheels are inside the outline, so the solid shape is narrower between them.
        solid(
            "chassis",
            box((LENGTH, WHEEL_DISTANCE - 0.06, _BODY_HEIGHT)),
            _YELLOW,
            f"0 0 {_GROUND + _BODY_HEIGHT / 2:g} 0 0 0",
        )
        + together(
            visual(
                f"{side}_{end}_cover",
                box((LENGTH / 2 - 0.10, 0.06, _BODY_HEIGHT)),
                _YELLOW,
                f"{x:g} {y:g} {_GROUND + _BODY_HEIGHT / 2:g} 0 0 0",
            )
            for side, y in (("left", WIDTH / 2 - 0.03), ("right", 0.03 - WIDTH / 2))
            for end, x in (("front", LENGTH / 4 + 0.05), ("rear", -LENGTH / 4 - 0.05))
        )
        + solid("column", box((0.26, 0.24, column)), GRAY, f"0 0 {top + column / 2:g} 0 0 0")
        + solid(
            "tray",
            box((0.40, 0.34, _TRAY_THICKNESS)),
            _WHITE,
            f"0 0 {TRAY_HEIGHT - _TRAY_THICKNESS / 2:g} 0 0 0",
            TABLE_FRICTION,
        )
        # A dark field shows where the part stands, and the green light shows the front side.
        + visual("mark", box((0.14, 0.07, 0.002)), GRAY, f"0 0 {TRAY_HEIGHT:g} 0 0 0")
        + visual(
            "light", box((0.004, 0.22, 0.02)), _GREEN, f"{LENGTH / 2:g} 0 {top - 0.03:g} 0 0 0"
        )
        + visual(
            "scanner", cylinder(0.04, 0.05), DARK, f"{LENGTH / 2 - 0.06:g} 0 {top + 0.025:g} 0 0 0"
        )
        # Two balls without friction keep the body level. The two wheels do the remaining work.
        + together(
            solid(
                f"{end}_caster",
                sphere(_CASTER_RADIUS),
                DARK,
                f"{x:g} 0 {_CASTER_RADIUS:g} 0 0 0",
                friction=0.0,
            )
            for end, x in (("front", LENGTH / 2 - 0.05), ("rear", 0.05 - LENGTH / 2))
        )
    )
    # The battery is low in the body, so that the vehicle cannot fall over.
    mass = inertia(40, (LENGTH, WIDTH, _BODY_HEIGHT)).replace(
        "<inertial>", "<inertial><pose>0 0 0.10 0 0 0</pose>"
    )
    return f"<link name='body'>{mass}{detailed.look('body', body)}</link>"


def _wheel(side: str, sign: int, detailed: DetailedModel) -> str:
    # A cylinder touches the floor only at one of its two edges, and the vehicle then turns around a
    # point beside its center. A ball touches the floor in the middle of the wheel.
    wheel = contact("tire", sphere(WHEEL_RADIUS), friction=1.0)
    wheel += visual("tire", cylinder(WHEEL_RADIUS, _WHEEL_WIDTH), DARK)
    wheel += visual("hub", cylinder(WHEEL_RADIUS / 2, _WHEEL_WIDTH + 0.002), GRAY)
    size = (2 * WHEEL_RADIUS, 2 * WHEEL_RADIUS, _WHEEL_WIDTH)
    y = sign * WHEEL_DISTANCE / 2
    # The wheel lies on its side in the frame of the vehicle, so the frame lies on its side in the
    # wheel.
    vehicle = f"0 {WHEEL_RADIUS:g} {-y:g} {math.pi / 2:.6f} 0 0"
    wheel = detailed.look(f"{side}_wheel", wheel, origin=vehicle)
    return (
        f"<link name='{side}_wheel'>"
        f"<pose>0 {y:g} {WHEEL_RADIUS:g} {-math.pi / 2:.6f} 0 0</pose>"
        f"{inertia(1.5, size)}{wheel}</link>"
        f"<joint name='{side}' type='revolute'><parent>body</parent><child>{side}_wheel</child>"
        "<axis><xyz>0 0 1</xyz></axis></joint>"
    )


def vehicle_model(name: str, dock: Place, locks: PartLocks, detailed: DetailedModel) -> str:
    """Return a vehicle that stands in a dock."""
    return (
        f"<model name='{name}'><pose>{dock.x:g} {dock.y:g} 0 0 0 {dock.turn:g}</pose>"
        + _body(detailed)
        + _wheel("left", 1, detailed)
        + _wheel("right", -1, detailed)
        + system(
            "diff-drive",
            "DiffDrive",
            "<left_joint>left</left_joint><right_joint>right</right_joint>"
            f"<wheel_separation>{WHEEL_DISTANCE:g}</wheel_separation>"
            f"<wheel_radius>{WHEEL_RADIUS:g}</wheel_radius>"
            f"<topic>/{name}/cmd_vel</topic><odom_topic>/{name}/odometry</odom_topic>"
            f"<tf_topic>/{name}/tf</tf_topic>",
        )
        + locks.of(name)
        + "</model>"
    )
