"""Writes the layout of the Gazebo window. It shows only the factory, and no tools."""

import math

from estafet_common.run_file import Arm, Place, RunFile, StorageRobot

_WINDOW = (
    "<window><width>1280</width><height>800</height><title>Estafet</title>"
    "<dialog_on_exit>false</dialog_on_exit>"
    "<menus><drawer visible='false'></drawer><plugins visible='false'></plugins></menus></window>"
)
# These plugins have no view, but Gazebo makes a panel for each one.
_HIDDEN = (
    "<gz-gui><property key='resizable' type='bool'>false</property>"
    "<property key='width' type='double'>5</property>"
    "<property key='height' type='double'>5</property>"
    "<property key='state' type='string'>floating</property>"
    "<property key='showTitleBar' type='bool'>false</property></gz-gui>"
)


def _view_of_machines(arm: Arm, machines: list[Place]) -> str:
    # The machines stand beside the arm. From the other side, the camera sees their open front.
    side = 1 if sum(machine.x - arm.x for machine in machines) < 0 else -1
    turn = math.pi / 2 + side * 0.69
    return f"{arm.x + side * 0.95:g} {arm.y - 1.35:g} 1.75 0 0.48 {turn:.2f}"


def _view_of_rack(arm: Arm, rack: StorageRobot) -> str:
    # The front of the rack points to the arm, so the camera stands on the side of the arm.
    side = 1 if rack.x < arm.x else -1
    turn = math.pi / 2 + side * 0.56
    return f"{arm.x + side * 0.65:g} {arm.y - 1.75:g} 1.95 0 0.5 {turn:.2f}"


def _view_of_bay(arm: Arm) -> str:
    # The racks are around the arm, so the camera stands higher and farther away, behind the docks.
    return f"{arm.x - 1.3:g} {arm.y - 2:g} 2.2 0 0.56 0.99"


def _camera(run: RunFile) -> str:
    """Return where the camera stands. It looks at the area where the first part starts."""
    places = {place.name: place for place in run.places}
    first = run.parts[0] if run.parts else None
    area = places[first.start].area if first else run.arms[0].area
    ends = {places[first.start].type, first.end_type} if first else set()
    arm = next(arm for arm in run.arms if arm.area == area)
    if first and places[first.start].type == "bay":
        return _view_of_bay(arm)
    rack = next((robot for robot in run.storage_robots if robot.area == area), None)
    if rack and "storage" in ends:
        return _view_of_rack(arm, rack)
    machines = [places[machine.name] for machine in run.machines if machine.area == area]
    return _view_of_machines(arm, machines)


def window_layout(run: RunFile) -> str:
    """Return the layout of the window."""
    return (
        _WINDOW + "<plugin filename='MinimalScene' name='3D View'><gz-gui><title>3D View</title>"
        "<property type='bool' key='showTitleBar'>false</property>"
        "<property type='string' key='state'>docked</property></gz-gui>"
        "<engine>ogre2</engine><scene>scene</scene><ambient_light>0.5 0.5 0.5</ambient_light>"
        "<background_color>0.86 0.89 0.92</background_color>"
        f"<camera_pose>{_camera(run)}</camera_pose></plugin>"
        + "".join(
            f"<plugin filename='{file}' name='{name}'>{_HIDDEN}</plugin>"
            for file, name in (
                ("GzSceneManager", "Scene Manager"),
                ("InteractiveViewControl", "Interactive view control"),
            )
        )
        + "\n"
    )
