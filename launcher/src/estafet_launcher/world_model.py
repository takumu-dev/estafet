"""Writes the 3D world for Gazebo in the SDF format."""

import math
from dataclasses import dataclass

from estafet_common.arm_kinematics import (
    FOREARM_LENGTH,
    REST_JOINTS,
    SHOULDER_HEIGHT,
    TOOL_LENGTH,
    UPPER_ARM_LENGTH,
)
from estafet_common.run_file import Arm, Part, Place, RunFile

# With 1 ms, the simulation is too near to real time on a laptop.
STEP_SECONDS = 0.002
# The most force that a finger can use, in newtons. The arms close with 60 N.
_FINGER_FORCE_LIMIT = 80.0
# How fast the arm follows its target, in radians per second. Each joint is a spring with a damper,
# and this number sets both. With an exact speed for each joint instead, the physics engine cannot
# also hold a part between the fingers, and heavy parts fall while the arm moves.
_DRIVE_FREQUENCY = 40.0
# From the hand to the joint of the fingers, and the length of the fingers.
_PALM_OFFSET = 0.09
_FINGER_LENGTH = 0.14
# How much friction the surfaces have.
_TABLE_FRICTION = 0.8
_GRIP_FRICTION = 1.0
# The rack is a little longer than its row of places.
_RACK_DEPTH = 0.24
_RACK_MARGIN = 0.15

_GRAY = "0.30 0.30 0.33"
_DARK = "0.08 0.08 0.09"
_ORANGE = "0.95 0.45 0.10"
_WOOD = "0.55 0.45 0.35"
_PURPLE = "0.52 0.34 0.62"
_GLASS = "0.35 0.75 0.95"
_FLOOR = "0.75 0.77 0.78"
_MATERIAL_COLORS = {
    "aluminum": "0.70 0.74 0.80",
    "steel": "0.25 0.42 0.70",
    "plastic": "0.90 0.25 0.20",
}

type _Size = tuple[float, float, float]


@dataclass(frozen=True, slots=True)
class _Joint:
    """A joint that a motor turns. The names of the links are those in the model."""

    name: str
    parent: str
    child: str
    axis: str
    limits: tuple[float, float]
    # The most torque of the motor, in newton metres.
    effort: float
    # How much mass the motor turns when the arm is long, in kg m². It sets the stiffness.
    load: float

    @property
    def stiffness(self) -> float:
        """The torque for each radian between the joint and its target."""
        return self.load * _DRIVE_FREQUENCY**2

    @property
    def damping(self) -> float:
        """The torque against each radian per second. The joint then stops without swinging."""
        return 2 * self.load * _DRIVE_FREQUENCY


_JOINTS = (
    _Joint("yaw", "base", "turret", "0 0 1", (-3.3, 3.3), 200, 1.9),
    _Joint("shoulder", "turret", "upper_arm", "0 1 0", (-2, 2.5), 300, 2.9),
    _Joint("elbow", "upper_arm", "forearm", "0 1 0", (-0.1, 2.9), 200, 0.5),
    _Joint("wrist", "forearm", "hand", "0 1 0", (-3.1, 3.1), 80, 0.075),
    _Joint("roll", "hand", "palm", "0 0 1", (-6.3, 6.3), 40, 0.0075),
)


@dataclass(frozen=True, slots=True)
class _Link:
    """A part of the arm above the base. Its origin is `offset` above the origin of its parent."""

    name: str
    parent: str
    offset: float
    mass: float
    size: _Size
    shape: str


def _box(size: _Size) -> str:
    return f"<box><size>{size[0]:g} {size[1]:g} {size[2]:g}</size></box>"


def _cylinder(radius: float, length: float) -> str:
    return f"<cylinder><radius>{radius:g}</radius><length>{length:g}</length></cylinder>"


def _visual(name: str, geometry: str, color: str, pose: str = "0 0 0 0 0 0") -> str:
    return (
        f"<visual name='{name}_visual'><pose>{pose}</pose><geometry>{geometry}</geometry>"
        f"<material><ambient>{color} 1</ambient><diffuse>{color} 1</diffuse>"
        "<specular>0.2 0.2 0.2 1</specular></material></visual>"
    )


def _solid(
    name: str, geometry: str, color: str, pose: str = "0 0 0 0 0 0", friction: float = 0.8
) -> str:
    """Return a shape that people see and that other objects touch."""
    return (
        f"<collision name='{name}_collision'><pose>{pose}</pose><geometry>{geometry}</geometry>"
        f"<surface><friction><ode><mu>{friction:g}</mu><mu2>{friction:g}</mu2></ode></friction>"
        f"</surface></collision>{_visual(name, geometry, color, pose)}"
    )


def _inertia(mass: float, size: _Size) -> str:
    x, y, z = (length * length for length in size)
    return (
        f"<inertial><mass>{mass:g}</mass><inertia><ixx>{mass * (y + z) / 12:.6g}</ixx>"
        f"<iyy>{mass * (x + z) / 12:.6g}</iyy><izz>{mass * (x + y) / 12:.6g}</izz>"
        "</inertia></inertial>"
    )


def _system(file: str, name: str, content: str = "") -> str:
    return (
        f"<plugin filename='gz-sim-{file}-system' name='gz::sim::systems::{name}'>"
        f"{content}</plugin>"
    )


def _fixed_model(name: str, pose: str, content: str) -> str:
    return (
        f"<model name='{name}'><static>true</static><pose>{pose}</pose>"
        f"<link name='body'>{content}</link></model>"
    )


def _rack(row: list[Place]) -> str:
    """Return one table under a row of places."""
    first, last = row[0], row[-1]
    row_length = math.dist((first.x, first.y), (last.x, last.y))
    name = first.name.rsplit("-", 1)[0]
    turn = first.turn - math.pi / 2
    height = first.z
    offsets = [math.dist((first.x, first.y), (place.x, place.y)) - row_length / 2 for place in row]
    marks = "".join(
        # A dark field shows each place.
        _visual(f"mark_{index}", _box((0.07, 0.14, 0.002)), _GRAY, f"{x:g} 0 {height:g} 0 0 0")
        for index, x in enumerate(offsets)
    )
    table = _solid(
        "table",
        _box((row_length + _RACK_MARGIN, _RACK_DEPTH, height)),
        _WOOD,
        f"0 0 {height / 2:g} 0 0 0",
        _TABLE_FRICTION,
    )
    pose = f"{(first.x + last.x) / 2:g} {(first.y + last.y) / 2:g} 0 0 0 {turn:g}"
    return _fixed_model(name, pose, table + marks)


def _inspection_machine(place: Place) -> str:
    """Return a table with a camera above the place. The front side has no wall, for the arm."""
    height = place.z
    table_size = (0.5, 0.55, height)
    content = (
        _solid(
            "table",
            _box(table_size),
            _PURPLE,
            f"0 0.075 {height / 2:g} 0 0 0",
            _TABLE_FRICTION,
        )
        + _visual("mark", _box((0.09, 0.16, 0.002)), _GRAY, f"0 0 {height:g} 0 0 0")
        + _solid("column", _box((0.12, 0.10, 0.90)), _GRAY, f"0 0.28 {height + 0.45:g} 0 0 0")
        + _solid("beam", _box((0.08, 0.32, 0.06)), _GRAY, f"0 0.12 {height + 0.87:g} 0 0 0")
        + _solid("camera", _cylinder(0.05, 0.12), _DARK, f"0 0 {height + 0.78:g} 0 0 0")
        + _visual("lens", _cylinder(0.035, 0.01), _GLASS, f"0 0 {height + 0.717:g} 0 0 0")
    )
    pose = f"{place.x:g} {place.y:g} 0 0 0 {place.turn - math.pi / 2:g}"
    return _fixed_model(place.name, pose, content)


def _part(part: Part, place: Place) -> str:
    size = (part.length, part.width, part.height)
    color = _MATERIAL_COLORS[part.material]
    if part.shape == "tube":
        body = _solid("shape", _cylinder(part.width / 2, part.height), color, friction=1.0)
        # A dark circle on the end shows that the tube is hollow.
        body += _visual(
            "hole",
            _cylinder(part.width / 2 - 0.006, 0.001),
            _DARK,
            f"0 0 {part.height / 2:g} 0 0 0",
        )
    else:
        body = _solid("shape", _box(size), color, friction=_GRIP_FRICTION)
    # The part starts 1 mm above the surface, so that the two do not overlap.
    z = place.z + part.height / 2 + 0.001
    return (
        f"<model name='{part.name}'><pose>{place.x:g} {place.y:g} {z:g} 0 0 {place.turn:g}</pose>"
        f"<link name='body'>{_inertia(part.mass, size)}{body}</link></model>"
    )


def _arm_link(link: _Link) -> str:
    # The motors of a real arm carry its weight, so the links have no gravity.
    return (
        f"<link name='{link.name}'><gravity>false</gravity>"
        f"<pose relative_to='{link.parent}'>0 0 {link.offset:g} 0 0 0</pose>"
        f"{_inertia(link.mass, link.size)}{link.shape}</link>"
    )


def _arm_joint(joint: _Joint) -> str:
    return (
        f"<joint name='{joint.name}' type='revolute'><parent>{joint.parent}</parent>"
        f"<child>{joint.child}</child><axis><xyz>{joint.axis}</xyz>"
        f"<limit><lower>{joint.limits[0]:g}</lower><upper>{joint.limits[1]:g}</upper>"
        f"<effort>{joint.effort:g}</effort><velocity>3</velocity></limit>"
        f"<dynamics><damping>{joint.damping:g}</damping></dynamics></axis></joint>"
    )


def _arm_motor(arm: str, joint: _Joint, position: float) -> str:
    return _system(
        "joint-position-controller",
        "JointPositionController",
        f"<joint_name>{joint.name}</joint_name><topic>/{arm}/{joint.name}</topic>"
        f"<initial_position>{position:.5f}</initial_position>"
        f"<p_gain>{joint.stiffness:g}</p_gain><i_gain>0</i_gain><d_gain>0</d_gain>"
        f"<cmd_max>{joint.effort:g}</cmd_max><cmd_min>{-joint.effort:g}</cmd_min>",
    )


def _finger(side: str, sign: int) -> str:
    size = (0.04, 0.012, _FINGER_LENGTH)
    return (
        f"<link name='{side}_finger'><gravity>false</gravity>"
        f"<pose relative_to='palm'>0 {sign * 0.055:g} {_PALM_OFFSET:g} 0 0 0</pose>"
        f"{_inertia(0.15, size)}{_solid('body', _box(size), _DARK, friction=_GRIP_FRICTION)}</link>"
        f"<joint name='{side}' type='prismatic'><parent>palm</parent><child>{side}_finger</child>"
        f"<axis><xyz>0 {-sign} 0</xyz><limit><lower>0</lower><upper>0.045</upper>"
        f"<effort>{_FINGER_FORCE_LIMIT:g}</effort><velocity>0.2</velocity></limit>"
        "<dynamics><damping>20</damping></dynamics></axis></joint>"
        + _system("apply-joint-force", "ApplyJointForce", f"<joint_name>{side}</joint_name>")
    )


def _arm(arm: Arm) -> str:
    """Return an arm. A joint and a link must not have the same name: Gazebo then loads nothing."""
    base_height = SHOULDER_HEIGHT - 0.1
    # The hand is where the fingers hold a part, 0.02 m below the middle of the fingers.
    wrist_to_palm = TOOL_LENGTH - _PALM_OFFSET - 0.02
    upper, fore = UPPER_ARM_LENGTH, FOREARM_LENGTH
    base = (
        f"<link name='base'><pose>0 0 {base_height / 2:g} 0 0 0</pose>"
        f"{_inertia(30, (0.2, 0.2, base_height))}"
        f"{_solid('body', _cylinder(0.09, base_height), _GRAY)}</link>"
        "<joint name='foot' type='fixed'><parent>world</parent><child>base</child></joint>"
    )
    turret = _solid("body", _cylinder(0.075, 0.16), _ORANGE, "0 0 -0.02 0 0 0")
    upper_arm = _solid("body", _box((0.07, 0.07, upper - 0.1)), _ORANGE, f"0 0 {upper / 2:g} 0 0 0")
    forearm = _solid("body", _box((0.06, 0.06, fore - 0.1)), _ORANGE, f"0 0 {fore / 2:g} 0 0 0")
    # The joint has no weight and no contact. It only fills the space between the two arm parts.
    forearm += _visual("elbow", _cylinder(0.05, 0.08), _GRAY, "0 0 0 1.5708 0 0")
    hand = _solid("body", _cylinder(0.03, 0.06), _GRAY, "0 0 0.03 0 0 0")
    palm = _solid("body", _box((0.05, 0.16, 0.03)), _GRAY)
    links = (
        _Link("turret", "base", base_height / 2 + 0.1, 5, (0.14, 0.14, 0.14), turret),
        _Link("upper_arm", "turret", 0, 4, (0.08, 0.08, upper), upper_arm),
        _Link("forearm", "upper_arm", upper, 3, (0.07, 0.07, fore), forearm),
        _Link("hand", "forearm", fore, 1, (0.06, 0.06, 0.08), hand),
        _Link("palm", "hand", wrist_to_palm, 0.6, (0.05, 0.14, 0.04), palm),
    )
    motors = "".join(
        _arm_motor(arm.name, joint, position)
        for joint, position in zip(_JOINTS, REST_JOINTS, strict=True)
    )
    return (
        f"<model name='{arm.name}'><pose>{arm.x:g} {arm.y:g} 0 0 0 0</pose>"
        + base
        + "".join(_arm_link(link) for link in links)
        + "".join(_arm_joint(joint) for joint in _JOINTS)
        + _finger("left", 1)
        + _finger("right", -1)
        + motors
        + _system(
            "joint-state-publisher",
            "JointStatePublisher",
            f"<topic>/{arm.name}/joint_states</topic>",
        )
        + "</model>"
    )


def _rows(run: RunFile) -> list[list[Place]]:
    """Return the places that are not in a machine, one list for each row."""
    rows: dict[str, list[Place]] = {}
    for place in run.places:
        if place.type != "machine":
            rows.setdefault(place.name.rsplit("-", 1)[0], []).append(place)
    return list(rows.values())


def world_model(run: RunFile) -> str:
    """Return the 3D world of a run."""
    places = {place.name: place for place in run.places}
    return (
        "<?xml version='1.0'?><sdf version='1.11'><world name='estafet'>"
        f"<physics name='steps' type='ignored'><max_step_size>{STEP_SECONDS:g}</max_step_size>"
        "<real_time_factor>1</real_time_factor></physics>"
        + _system("physics", "Physics")
        + _system("user-commands", "UserCommands")
        + _system("scene-broadcaster", "SceneBroadcaster")
        + "<scene><ambient>0.55 0.55 0.55 1</ambient><background>0.86 0.89 0.92 1</background>"
        "<grid>false</grid></scene>"
        "<light type='directional' name='sun'><cast_shadows>true</cast_shadows>"
        "<pose>0 0 10 0 0 0</pose><diffuse>0.9 0.9 0.9 1</diffuse>"
        "<direction>0.3 0.4 -0.85</direction></light>"
        + _fixed_model(
            "floor",
            "0 0 0 0 0 0",
            _solid("floor", "<plane><normal>0 0 1</normal><size>30 30</size></plane>", _FLOOR),
        )
        + "".join(_rack(row) for row in _rows(run))
        + "".join(_inspection_machine(places[machine.name]) for machine in run.machines)
        + "".join(_arm(arm) for arm in run.arms)
        + "".join(_part(part, places[part.start]) for part in run.parts)
        + "</world></sdf>\n"
    )
