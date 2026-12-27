"""The simulated hardware in Gazebo. Only this module uses the libraries of Gazebo."""

import asyncio
import functools
import itertools
import math
import time
from typing import cast

from estafet_common import RunClock
from estafet_common.arm_kinematics import JOINT_NAMES, Joints
from estafet_common.machine_movements import MACHINE_MOVEMENTS
from estafet_common.run_file import RunFile
from gz.msgs.clock_pb2 import Clock
from gz.msgs.double_pb2 import Double
from gz.msgs.material_color_pb2 import MaterialColor
from gz.msgs.model_pb2 import Model
from gz.msgs.pose_v_pb2 import Pose_V
from gz.msgs.twist_pb2 import Twist
from gz.transport import Node

from estafet_world.simulation import LightColor, PartPose, VehiclePose

_FINGERS = ("left", "right")
# Gazebo sends the clock 500 times in a second. The world program needs it 100 times.
_CLOCK_INTERVAL = 0.0099
# Red, green and blue, from 0 to 1.
_LIGHT_COLORS = {
    LightColor.GREEN: (0.10, 0.90, 0.25),
    LightColor.YELLOW: (1.00, 0.75, 0.05),
    LightColor.RED: (0.95, 0.10, 0.08),
}
# Gazebo sends the color of a light to its window only when it changes, and the window sometimes
# misses it. The devices repeat their state every 2 seconds. With this small difference, nobody sees
# that each repeat has a new color, but the window gets it.
_LIGHT_SHADES = (0.0, 0.01)


class Gazebo:
    """Speaks with a Gazebo server on the same computer.

    It implements `Simulation` and `MachineSimulation`.

    Gazebo calls the functions `_on_...` from its own threads. They only replace a value, or give
    the work to the event loop.
    """

    def __init__(self, run: RunFile, loop: asyncio.AbstractEventLoop) -> None:
        """Connect to all arms, vehicles and parts of the run."""
        self._clock = RunClock()
        self._loop = loop
        self._last_tick = -math.inf
        self._vehicles = tuple(vehicle.name for vehicle in run.vehicles)
        # The parts and the vehicles. All other objects stand on the floor.
        self._moving = frozenset([*(part.name for part in run.parts), *self._vehicles])
        self._arms = tuple(arm.name for arm in run.arms)
        self._joints: dict[str, Joints] = {}
        self._poses: dict[str, PartPose] = {}
        self._node = Node()
        self._joint_publishers = {
            arm: [self._node.advertise(f"/{arm}/{joint}", Double) for joint in JOINT_NAMES]
            for arm in self._arms
        }
        self._finger_publishers = {
            arm: [
                self._node.advertise(f"/model/{arm}/joint/{finger}/cmd_force", Double)
                for finger in _FINGERS
            ]
            for arm in self._arms
        }
        self._vehicle_publishers = {
            vehicle: self._node.advertise(f"/{vehicle}/cmd_vel", Twist)
            for vehicle in self._vehicles
        }
        self._machine_publishers = {
            (machine.name, part.name): self._node.advertise(f"/{machine.name}/{part.name}", Double)
            for machine in run.machines
            for part in MACHINE_MOVEMENTS.get(machine.type, ())
        }
        self._light_shades = {
            machine.name: itertools.cycle(_LIGHT_SHADES) for machine in run.machines
        }
        self._light_publisher = self._node.advertise("/world/estafet/material_color", MaterialColor)
        self._node.subscribe(Clock, "/world/estafet/clock", self._on_clock)
        self._node.subscribe(Pose_V, "/world/estafet/dynamic_pose/info", self._on_poses)
        for arm in self._arms:
            self._node.subscribe(
                Model, f"/{arm}/joint_states", functools.partial(self._on_joints, arm)
            )

    @property
    def clock(self) -> RunClock:
        """The clock of the simulation."""
        return self._clock

    async def wait_until_complete(self, timeout_seconds: float) -> bool:
        """Wait until Gazebo reports each object that can move. Return False when it does not."""
        end = time.monotonic() + timeout_seconds
        while time.monotonic() < end:
            if self._joints.keys() >= set(self._arms) and self._poses.keys() >= self._moving:
                return True
            await asyncio.sleep(0.1)
        return False

    def command_joints(self, arm: str, joints: Joints) -> None:
        """Set the target of each joint of an arm."""
        for publisher, position in zip(self._joint_publishers[arm], joints, strict=True):
            publisher.publish(Double(data=position))

    def joints(self, arm: str) -> Joints:
        """Return the real joint positions of an arm."""
        return self._joints[arm]

    def command_fingers(self, arm: str, force: float) -> None:
        """Set the force of each finger."""
        for publisher in self._finger_publishers[arm]:
            publisher.publish(Double(data=force))

    def part_pose(self, part: str) -> PartPose:
        """Return the real position of a part."""
        return self._poses[part]

    def command_vehicle(self, vehicle: str, speed: float, turn_speed: float) -> None:
        """Set the speed of a vehicle."""
        command = Twist()
        command.linear.x = speed
        command.angular.z = turn_speed
        self._vehicle_publishers[vehicle].publish(command)

    def vehicle_pose(self, vehicle: str) -> VehiclePose:
        """Return the real position of a vehicle."""
        pose = self._poses[vehicle]
        return VehiclePose(pose.x, pose.y, pose.turn)

    def command_machine_part(self, machine: str, part: str, position: float) -> None:
        """Set the target of the joint of a moving part."""
        self._machine_publishers[machine, part].publish(Double(data=position))

    def command_light(self, machine: str, color: LightColor) -> None:
        """Set the color of the signal light of a machine."""
        command = MaterialColor()
        command.entity.name = f"{machine}::body::light_visual"
        shade = next(self._light_shades[machine])
        # The light also shines in the shadow of the machine.
        for value in (command.ambient, command.diffuse, command.emissive):
            value.r, value.g, value.b = (part + shade for part in _LIGHT_COLORS[color])
            value.a = 1.0
        self._light_publisher.publish(command)

    def _on_clock(self, message: Clock) -> None:
        now = message.sim.sec + message.sim.nsec * 1e-9
        if now - self._last_tick >= _CLOCK_INTERVAL:
            self._last_tick = now
            self._loop.call_soon_threadsafe(self._clock.advance_to, now)

    def _on_poses(self, message: Pose_V) -> None:
        poses = {}
        for pose in message.pose:
            if pose.name in self._moving:
                p, q = pose.position, pose.orientation
                # The direction of the x axis of the object, seen from above.
                turn = math.atan2(2 * (q.w * q.z + q.x * q.y), 1 - 2 * (q.y**2 + q.z**2))
                poses[pose.name] = PartPose(p.x, p.y, p.z, turn)
        self._poses = poses

    def _on_joints(self, arm: str, message: Model) -> None:
        positions = {joint.name: joint.axis1.position for joint in message.joint}
        self._joints[arm] = cast("Joints", tuple(positions[name] for name in JOINT_NAMES))
