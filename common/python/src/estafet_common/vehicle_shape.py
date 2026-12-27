"""The size of a vehicle. The program of the vehicle, the 3D world and the checks use it.

Lengths are in metres. The origin of the vehicle is on the floor under the center of its tray, and
it looks along x.
"""

import math

LENGTH = 0.50
WIDTH = 0.40
# The tray has the same height as all other surfaces where parts stand.
TRAY_HEIGHT = 0.45
WHEEL_RADIUS = 0.08
# Between the middle of the left wheel and the middle of the right wheel.
WHEEL_DISTANCE = 0.34
# The free space around a vehicle that drives.
CLEARANCE = 0.05
# The corners need this space when the vehicle turns.
TURN_RADIUS = math.hypot(LENGTH, WIDTH) / 2
# From the center of a dock to the point where a vehicle can turn, also when a different vehicle
# stands in the dock.
APPROACH_DISTANCE = LENGTH / 2 + TURN_RADIUS + CLEARANCE
