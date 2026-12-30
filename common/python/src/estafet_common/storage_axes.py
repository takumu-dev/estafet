"""The axes of a storage robot. The 3D world and the world program use them.

A position is the one of `AxisPositions` in api/world/world.proto, in metres.
"""

from typing import NamedTuple


class AxisPositions(NamedTuple):
    """Where the fork is: along the columns, above the floor, and across the lane."""

    along: float
    height: float
    reach: float


# Each axis has a joint with this name in the 3D world.
AXIS_NAMES = AxisPositions._fields
# The middle stage of the fork goes half of the way of the fork. It has its own joint.
STAGE_JOINT = "stage"
# Where the fork is at the start of a run. The joints then have the position 0.
START_POSITIONS = AxisPositions(along=0.0, height=0.55, reach=0.0)
