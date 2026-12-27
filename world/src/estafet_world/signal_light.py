"""The colors of the signal lights in the 3D world."""

import itertools

from estafet_world.simulation import LightColor

# Red, green and blue, from 0 to 1.
type Rgb = tuple[float, float, float]

_COLORS: dict[LightColor, Rgb] = {
    LightColor.GREEN: (0.10, 0.90, 0.25),
    LightColor.YELLOW: (1.00, 0.75, 0.05),
    LightColor.RED: (0.95, 0.10, 0.08),
}
_SHADES = (0.0, -0.01)


class SignalLight:
    """One signal light. It never gives the same color two times one after the other.

    Gazebo sends the color of a light to its window only when it changes, and the window sometimes
    misses it. The devices repeat their state every 2 seconds. Nobody sees the small difference
    between two repeats, but the window gets each of them.
    """

    def __init__(self) -> None:
        """Start with the exact colors."""
        self._shades = itertools.cycle(_SHADES)

    def next(self, color: LightColor) -> Rgb:
        """Return the values for the next command."""
        shade = next(self._shades)
        red, green, blue = _COLORS[color]
        return red + shade, green + shade, blue + shade
