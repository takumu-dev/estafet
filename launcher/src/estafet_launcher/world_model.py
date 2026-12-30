"""Writes the 3D world for Gazebo in the SDF format."""

import itertools
from dataclasses import dataclass

from estafet_common.arm_kinematics import (
    FINGER_GAP,
    FOREARM_LENGTH,
    REST_JOINTS,
    SHOULDER_HEIGHT,
    TOOL_LENGTH,
    UPPER_ARM_LENGTH,
)
from estafet_common.machine_movements import MACHINE_MOVEMENTS
from estafet_common.run_file import Arm, Part, Place, PlaceType, RunFile

from estafet_launcher.detailed_models import DetailedModel, DetailedModels
from estafet_launcher.footprints import (
    ARM_BASE_RADIUS,
    RACK_DEPTH,
    Row,
    rows,
)
from estafet_launcher.machine_models import MACHINE_MODELS
from estafet_launcher.part_locks import PartLocks
from estafet_launcher.shapes import (
    DARK,
    GRAY,
    TABLE_FRICTION,
    Shapes,
    Size,
    box,
    contact,
    cylinder,
    fixed_model,
    inertia,
    solid,
    system,
    visual,
)
from estafet_launcher.storage_model import storage_model
from estafet_launcher.vehicle_model import vehicle_model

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
_FINGER_THICKNESS = 0.012
# The folder in models/ for the racks with each type of place.
_RACK_MODELS: dict[PlaceType, str] = {"waiting": "rack", "bay": "bay", "reject": "reject"}
# How much friction the parts and the fingers have.
_GRIP_FRICTION = 1.0

_ORANGE = "0.95 0.45 0.10"
_WOOD = "0.55 0.45 0.35"
_FLOOR = "0.75 0.77 0.78"
_MATERIAL_COLORS = {
    "aluminum": "0.70 0.74 0.80",
    "steel": "0.25 0.42 0.70",
    "plastic": "0.90 0.25 0.20",
}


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
    size: Size
    shape: Shapes


def _rack(row: Row, locks: PartLocks, detailed: DetailedModel) -> str:
    """Return one table under a row of places. For the eyes, it has a piece for each place."""
    height, length = row.places[0].z, row.rack_length
    middle = f"0 0 {height / 2:g} 0 0 0"
    width = length / len(row.places)
    simple = (
        visual("table", box((width, RACK_DEPTH, height)), _WOOD, middle)
        # A dark field shows each place.
        + visual("mark", box((0.07, 0.14, 0.002)), GRAY, f"0 0 {height:g} 0 0 0")
    )
    pieces = [detailed.look("place", simple) for _ in row.places]
    pieces[0] += detailed.look("left_end", Shapes())
    pieces[-1] += detailed.look("right_end", Shapes())
    return fixed_model(
        row.name,
        f"{row.x:g} {row.y:g} 0 0 0 {row.turn:g}",
        contact("table", box((length, RACK_DEPTH, height)), middle, TABLE_FRICTION),
        "".join(
            f"<link name='place_{index}'><pose>{(index + 0.5) * width - length / 2:g} 0 0 0 0 0"
            f"</pose>{piece}</link>"
            for index, piece in enumerate(pieces)
        )
        + locks.of(row.name),
    )


def _part_model(part: Part) -> str:
    """Return the name of the detailed model of a part, for example plate-aluminum-120x50x25."""
    size = "x".join(f"{length * 1000:g}" for length in (part.length, part.width, part.height))
    return f"{part.shape}-{part.material}-{size}"


def _part(part: Part, place: Place, detailed: DetailedModel) -> str:
    size = (part.length, part.width, part.height)
    color = _MATERIAL_COLORS[part.material]
    if part.shape == "tube":
        body = solid("shape", cylinder(part.width / 2, part.height), color, friction=1.0)
        # A dark circle on the end shows that the tube is hollow.
        body += visual(
            "hole",
            cylinder(part.width / 2 - 0.006, 0.001),
            DARK,
            f"0 0 {part.height / 2:g} 0 0 0",
        )
    else:
        body = solid("shape", box(size), color, friction=_GRIP_FRICTION)
    # The part starts 1 mm above the surface, so that the two do not overlap.
    z = place.z + part.height / 2 + 0.001
    return (
        f"<model name='{part.name}'><pose>{place.x:g} {place.y:g} {z:g} 0 0 {place.turn:g}</pose>"
        f"<link name='body'>{inertia(part.mass, size)}{detailed.look('body', body)}"
        "</link></model>"
    )


def _above_the_floor(height: float, y: float = 0.0) -> str:
    """Return where the point on the floor under a straight arm is, for a link at this height."""
    return f"0 {-y:g} {-height:g} 0 0 0"


def _arm_link(link: _Link, height: float, detailed: DetailedModel) -> str:
    shape = detailed.look(link.name, link.shape, origin=_above_the_floor(height))
    # The motors of a real arm carry its weight, so the links have no gravity.
    return (
        f"<link name='{link.name}'><gravity>false</gravity>"
        f"<pose relative_to='{link.parent}'>0 0 {link.offset:g} 0 0 0</pose>"
        f"{inertia(link.mass, link.size)}{shape}</link>"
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
    return system(
        "joint-position-controller",
        "JointPositionController",
        f"<joint_name>{joint.name}</joint_name><topic>/{arm}/{joint.name}</topic>"
        f"<initial_position>{position:.5f}</initial_position>"
        f"<p_gain>{joint.stiffness:g}</p_gain><i_gain>0</i_gain><d_gain>0</d_gain>"
        f"<cmd_max>{joint.effort:g}</cmd_max><cmd_min>{-joint.effort:g}</cmd_min>",
    )


def _finger(side: str, sign: int, palm_height: float, detailed: DetailedModel) -> str:
    size = (0.04, _FINGER_THICKNESS, _FINGER_LENGTH)
    y = sign * (FINGER_GAP + _FINGER_THICKNESS) / 2
    shape = detailed.look(
        f"{side}_finger",
        solid("body", box(size), DARK, friction=_GRIP_FRICTION),
        origin=_above_the_floor(palm_height + _PALM_OFFSET, y),
    )
    return (
        f"<link name='{side}_finger'><gravity>false</gravity>"
        f"<pose relative_to='palm'>0 {y:g} {_PALM_OFFSET:g} 0 0 0</pose>"
        f"{inertia(0.15, size)}{shape}</link>"
        f"<joint name='{side}' type='prismatic'><parent>palm</parent><child>{side}_finger</child>"
        f"<axis><xyz>0 {-sign} 0</xyz><limit><lower>0</lower><upper>0.045</upper>"
        f"<effort>{_FINGER_FORCE_LIMIT:g}</effort><velocity>0.2</velocity></limit>"
        "<dynamics><damping>20</damping></dynamics></axis></joint>"
        + system("apply-joint-force", "ApplyJointForce", f"<joint_name>{side}</joint_name>")
    )


def _arm(arm: Arm, locks: PartLocks, detailed: DetailedModel) -> str:
    """Return an arm. A joint and a link must not have the same name: Gazebo then loads nothing."""
    base_height = SHOULDER_HEIGHT - 0.1
    # The hand is where the fingers hold a part, 0.02 m below the middle of the fingers.
    wrist_to_palm = TOOL_LENGTH - _PALM_OFFSET - 0.02
    upper, fore = UPPER_ARM_LENGTH, FOREARM_LENGTH
    base_shape = detailed.look(
        "base",
        solid("body", cylinder(ARM_BASE_RADIUS, base_height), GRAY),
        origin=_above_the_floor(base_height / 2),
    )
    base = (
        f"<link name='base'><pose>0 0 {base_height / 2:g} 0 0 0</pose>"
        f"{inertia(30, (0.2, 0.2, base_height))}"
        f"{base_shape}</link>"
        "<joint name='foot' type='fixed'><parent>world</parent><child>base</child></joint>"
    )
    turret = solid("body", cylinder(0.075, 0.16), _ORANGE, "0 0 -0.02 0 0 0")
    upper_arm = solid("body", box((0.07, 0.07, upper - 0.1)), _ORANGE, f"0 0 {upper / 2:g} 0 0 0")
    forearm = solid("body", box((0.06, 0.06, fore - 0.1)), _ORANGE, f"0 0 {fore / 2:g} 0 0 0")
    # The joint has no weight and no contact. It only fills the space between the two arm parts.
    forearm += visual("elbow", cylinder(0.05, 0.08), GRAY, "0 0 0 1.5708 0 0")
    hand = solid("body", cylinder(0.03, 0.06), GRAY, "0 0 0.03 0 0 0")
    palm = solid("body", box((0.05, 0.16, 0.03)), GRAY)
    links = (
        _Link("turret", "base", base_height / 2 + 0.1, 5, (0.14, 0.14, 0.14), turret),
        _Link("upper_arm", "turret", 0, 4, (0.08, 0.08, upper), upper_arm),
        _Link("forearm", "upper_arm", upper, 3, (0.07, 0.07, fore), forearm),
        _Link("hand", "forearm", fore, 1, (0.06, 0.06, 0.08), hand),
        _Link("palm", "hand", wrist_to_palm, 0.6, (0.05, 0.14, 0.04), palm),
    )
    # How high each link is while the arm is straight.
    heights = list(itertools.accumulate((link.offset for link in links), initial=base_height / 2))
    motors = "".join(
        _arm_motor(arm.name, joint, position)
        for joint, position in zip(_JOINTS, REST_JOINTS, strict=True)
    )
    return (
        f"<model name='{arm.name}'><pose>{arm.x:g} {arm.y:g} 0 0 0 0</pose>"
        # A locked part belongs to the arm. Without this, the fingers would go into the part.
        "<self_collide>true</self_collide>"
        + base
        + "".join(
            _arm_link(link, height, detailed)
            for link, height in zip(links, heights[1:], strict=True)
        )
        + "".join(_arm_joint(joint) for joint in _JOINTS)
        + _finger("left", 1, heights[-1], detailed)
        + _finger("right", -1, heights[-1], detailed)
        + motors
        + system(
            "joint-state-publisher",
            "JointStatePublisher",
            f"<topic>/{arm.name}/joint_states</topic>",
        )
        + locks.of(arm.name, "palm")
        + "</model>"
    )


def world_model(run: RunFile, detailed: DetailedModels, speed: float) -> str:
    """Return the 3D world of a run. An object without a detailed model has its simple shapes.

    The speed is 1 for real time. A slow computer can make the world slower.
    """
    places = {place.name: place for place in run.places}
    locks = PartLocks(tuple(part.name for part in run.parts))
    return (
        "<?xml version='1.0'?><sdf version='1.11'><world name='estafet'>"
        f"<physics name='steps' type='ignored'><max_step_size>{STEP_SECONDS:g}</max_step_size>"
        f"<real_time_factor>{speed:g}</real_time_factor></physics>"
        + system("physics", "Physics")
        + system("user-commands", "UserCommands")
        + system("scene-broadcaster", "SceneBroadcaster")
        + "<scene><ambient>0.55 0.55 0.55 1</ambient><background>0.86 0.89 0.92 1</background>"
        "<grid>false</grid></scene>"
        "<light type='directional' name='sun'><cast_shadows>true</cast_shadows>"
        "<pose>0 0 10 0 0 0</pose><diffuse>0.9 0.9 0.9 1</diffuse>"
        "<direction>0.3 0.4 -0.85</direction></light>"
        + fixed_model(
            "floor",
            "0 0 0 0 0 0",
            solid("floor", "<plane><normal>0 0 1</normal><size>30 30</size></plane>", _FLOOR),
        )
        + "".join(
            _rack(row, locks, detailed.named(_RACK_MODELS[row.places[0].type]))
            for row in rows(run.places)
        )
        + "".join(
            MACHINE_MODELS[machine.type].in_place(
                places[machine.name],
                MACHINE_MOVEMENTS.get(machine.type, ()),
                locks,
                detailed.of(machine.vendor, machine.model),
            )
            for machine in run.machines
        )
        + "".join(_arm(arm, locks, detailed.of(arm.vendor, arm.model)) for arm in run.arms)
        + "".join(
            storage_model(robot, locks, detailed.of(robot.vendor, robot.model))
            for robot in run.storage_robots
        )
        + "".join(
            vehicle_model(
                vehicle.name,
                places[vehicle.start],
                locks,
                detailed.of(vehicle.vendor, vehicle.model),
            )
            for vehicle in run.vehicles
        )
        + "".join(
            _part(part, places[part.start], detailed.named(_part_model(part))) for part in run.parts
        )
        + "</world></sdf>\n"
    )
