"""Writes the layout of the Gazebo window. It shows only the factory, and no tools."""

from estafet_common.run_file import RunFile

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


def window_layout(run: RunFile) -> str:
    """Return the layout, with a camera that looks at the first arm."""
    arm = run.arms[0]
    camera = f"{arm.x - 0.95:g} {arm.y - 1.35:g} 1.75 0 0.52 0.88"
    return (
        _WINDOW + "<plugin filename='MinimalScene' name='3D View'><gz-gui><title>3D View</title>"
        "<property type='bool' key='showTitleBar'>false</property>"
        "<property type='string' key='state'>docked</property></gz-gui>"
        "<engine>ogre2</engine><scene>scene</scene><ambient_light>0.5 0.5 0.5</ambient_light>"
        "<background_color>0.86 0.89 0.92</background_color>"
        f"<camera_pose>{camera}</camera_pose></plugin>"
        + "".join(
            f"<plugin filename='{file}' name='{name}'>{_HIDDEN}</plugin>"
            for file, name in (
                ("GzSceneManager", "Scene Manager"),
                ("InteractiveViewControl", "Interactive view control"),
            )
        )
        + "\n"
    )
