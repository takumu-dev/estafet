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
from estafet_common.part_locks import CLOSED, holders, lock_topics
from estafet_common.run_file import RunFile
from estafet_common.storage_axes import AXIS_NAMES, STAGE_JOINT, START_POSITIONS, AxisPositions
from gz.msgs.clock_pb2 import Clock
from gz.msgs.double_pb2 import Double
from gz.msgs.empty_pb2 import Empty
from gz.msgs.material_color_pb2 import MaterialColor
from gz.msgs.model_pb2 import Model
from gz.msgs.pose_v_pb2 import Pose_V
from gz.msgs.stringmsg_pb2 import StringMsg
from gz.msgs.twist_pb2 import Twist
from gz.transport import Node

from estafet_world.signal_light import SignalLight
from estafet_world.simulation import FingerForce, LightColor, PartPose, Poses, VehiclePose

_FINGERS = ("left", "right")
# Gazebo sends the clock 500 times in a second. The world program needs it 100 times.
_CLOCK_INTERVAL = 0.0099


class Gazebo:
    """Speaks with a Gazebo server on the same computer.

    It implements all interfaces of `estafet_world.simulation`.

    Gazebo calls the functions `_on_...` from its own threads. They only replace a value, or give
    the work to the event loop.
    """

    def __init__(self, run: RunFile, loop: asyncio.AbstractEventLoop) -> None:
        """Connect to all arms, vehicles and parts of the run."""
        self._clock = RunClock()
        self._loop = loop
        self._last_tick = -math.inf
        self._parts = frozenset(part.name for part in run.parts)
        self._vehicles = frozenset(vehicle.name for vehicle in run.vehicles)
        self._arms = tuple(arm.name for arm in run.arms)
        self._storage_robots = tuple(robot.name for robot in run.storage_robots)
        # The position of each joint of the arms and the storage robots.
        self._joints: dict[str, dict[str, float]] = {}
        self._finger_forces = {arm: FingerForce(force=0.0, since=0.0) for arm in self._arms}
        self._poses = Poses(time=0.0, parts={}, vehicles={})
        self._node = Node()
        self._locks = _Locks(self._node, run)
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
        self._axis_publishers = {
            robot: [
                self._node.advertise(f"/{robot}/{joint}", Double)
                for joint in (*AXIS_NAMES, STAGE_JOINT)
            ]
            for robot in self._storage_robots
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
        self._lights = {machine.name: SignalLight() for machine in run.machines}
        self._light_publisher = self._node.advertise("/world/estafet/material_color", MaterialColor)
        self._node.subscribe(Clock, "/world/estafet/clock", self._on_clock)
        self._node.subscribe(Pose_V, "/world/estafet/dynamic_pose/info", self._on_poses)
        for robot in (*self._arms, *self._storage_robots):
            self._node.subscribe(
                Model, f"/{robot}/joint_states", functools.partial(self._on_joints, robot)
            )

    @property
    def clock(self) -> RunClock:
        """The clock of the simulation."""
        return self._clock

    async def wait_until_complete(self, timeout_seconds: float) -> bool:
        """Wait until Gazebo reports each object that can move, and each lock listens.

        Return False when this does not occur.
        """
        end = time.monotonic() + timeout_seconds
        robots = {*self._arms, *self._storage_robots}
        while time.monotonic() < end:
            if (
                self._joints.keys() >= robots
                and self._poses.parts.keys() >= self._parts
                and self._poses.vehicles.keys() >= self._vehicles
                and self._locks.are_connected()
            ):
                return True
            await asyncio.sleep(0.1)
        return False

    def command_joints(self, arm: str, joints: Joints) -> None:
        """Set the target of each joint of an arm."""
        for publisher, position in zip(self._joint_publishers[arm], joints, strict=True):
            publisher.publish(Double(data=position))

    def joints(self, arm: str) -> Joints:
        """Return the real joint positions of an arm."""
        joints = self._joints[arm]
        return cast("Joints", tuple(joints[name] for name in JOINT_NAMES))

    def command_fingers(self, arm: str, force: float) -> None:
        """Set the force of each finger."""
        for publisher in self._finger_publishers[arm]:
            publisher.publish(Double(data=force))
        self._finger_forces[arm] = FingerForce(force, self._clock.now)

    def finger_force(self, arm: str) -> FingerForce:
        """Return the last command for the fingers."""
        return self._finger_forces[arm]

    def finger_ways(self, arm: str) -> tuple[float, float]:
        """Return how far each finger is from its open position."""
        joints = self._joints[arm]
        left, right = _FINGERS
        return joints[left], joints[right]

    def poses(self) -> Poses:
        """Return the newest real positions. All of them are from the same time."""
        return self._poses

    def close_lock(self, holder: str, part: str) -> None:
        """Ask for a lock that keeps the part where it is now, seen from the holder."""
        self._locks.close(holder, part)

    def open_lock(self, holder: str, part: str) -> None:
        """Ask to release the part."""
        self._locks.open(holder, part)

    def lock_is_closed(self, holder: str, part: str) -> bool:
        """Tell if the lock is closed. It obeys a command a little later."""
        return self._locks.is_closed(holder, part)

    def part_pose(self, part: str) -> PartPose:
        """Return the real position of a part."""
        return self._poses.parts[part]

    def command_axes(self, robot: str, positions: AxisPositions) -> None:
        """Set the target of each axis of a storage robot."""
        # The joints have the position 0 at the start.
        joints = [a - b for a, b in zip(positions, START_POSITIONS, strict=True)]
        targets = (*joints, positions.reach / 2)
        for publisher, position in zip(self._axis_publishers[robot], targets, strict=True):
            publisher.publish(Double(data=position))

    def axes(self, robot: str) -> AxisPositions:
        """Return the real positions of the axes of a storage robot."""
        joints = self._joints[robot]
        return AxisPositions(
            *(joints[name] + start for name, start in zip(AXIS_NAMES, START_POSITIONS, strict=True))
        )

    def command_vehicle(self, vehicle: str, speed: float, turn_speed: float) -> None:
        """Set the speed of a vehicle."""
        command = Twist()
        command.linear.x = speed
        command.angular.z = turn_speed
        self._vehicle_publishers[vehicle].publish(command)

    def vehicle_pose(self, vehicle: str) -> VehiclePose:
        """Return the real position of a vehicle."""
        return self._poses.vehicles[vehicle]

    def command_machine_part(self, machine: str, part: str, position: float) -> None:
        """Set the target of the joint of a moving part."""
        self._machine_publishers[machine, part].publish(Double(data=position))

    def command_light(self, machine: str, color: LightColor) -> None:
        """Set the color of the signal light of a machine."""
        command = MaterialColor()
        command.entity.name = f"{machine}::body::light_visual"
        red, green, blue = self._lights[machine].next(color)
        # The light also shines in the shadow of the machine.
        for value in (command.ambient, command.diffuse, command.emissive):
            value.r, value.g, value.b = red, green, blue
            value.a = 1.0
        self._light_publisher.publish(command)

    def _on_clock(self, message: Clock) -> None:
        now = message.sim.sec + message.sim.nsec * 1e-9
        if now - self._last_tick >= _CLOCK_INTERVAL:
            self._last_tick = now
            self._loop.call_soon_threadsafe(self._clock.advance_to, now)

    def _on_poses(self, message: Pose_V) -> None:
        parts, vehicles = {}, {}
        for pose in message.pose:
            p, q = pose.position, pose.orientation
            # The direction of the x axis of the object, seen from above.
            turn = math.atan2(2 * (q.w * q.z + q.x * q.y), 1 - 2 * (q.y**2 + q.z**2))
            if pose.name in self._parts:
                parts[pose.name] = PartPose(p.x, p.y, p.z, turn)
            elif pose.name in self._vehicles:
                vehicles[pose.name] = VehiclePose(p.x, p.y, turn)
        stamp = message.header.stamp
        self._poses = Poses(stamp.sec + stamp.nsec * 1e-9, parts, vehicles)

    def _on_joints(self, robot: str, message: Model) -> None:
        self._joints[robot] = {joint.name: joint.axis1.position for joint in message.joint}


class _Locks:
    """The locks between each part and each object that can hold it."""

    def __init__(self, node: Node, run: RunFile) -> None:
        """Connect to all locks. The launcher made them."""
        self._closed: set[tuple[str, str]] = set()
        self._close_publishers = {}
        self._open_publishers = {}
        for lock in itertools.product(holders(run), (part.name for part in run.parts)):
            topics = lock_topics(*lock)
            self._close_publishers[lock] = node.advertise(topics.close, Empty)
            self._open_publishers[lock] = node.advertise(topics.open, Empty)
            node.subscribe(StringMsg, topics.state, functools.partial(self._on_state, lock))

    def are_connected(self) -> bool:
        """Tell if each lock in Gazebo gets the commands."""
        publishers = (*self._close_publishers.values(), *self._open_publishers.values())
        return all(publisher.has_connections() for publisher in publishers)

    def close(self, holder: str, part: str) -> None:
        self._close_publishers[holder, part].publish(Empty())

    def open(self, holder: str, part: str) -> None:
        self._open_publishers[holder, part].publish(Empty())

    def is_closed(self, holder: str, part: str) -> bool:
        return (holder, part) in self._closed

    def _on_state(self, lock: tuple[str, str], message: StringMsg) -> None:
        if message.data == CLOSED:
            self._closed.add(lock)
        else:
            self._closed.discard(lock)
