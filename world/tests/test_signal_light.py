"""The window of Gazebo gets each color of a signal light."""

import itertools

import pytest
from estafet_world.signal_light import SignalLight
from estafet_world.simulation import LightColor


@pytest.mark.parametrize("color", LightColor)
def test_a_repeat_has_a_new_color_that_looks_the_same(color: LightColor) -> None:
    light = SignalLight()

    values = [light.next(color) for _ in range(4)]

    for before, after in itertools.pairwise(values):
        assert before != after
        assert before == pytest.approx(after, abs=0.011)
    assert all(0 <= part <= 1 for value in values for part in value)


def test_each_state_has_its_own_color() -> None:
    red, green, _ = SignalLight().next(LightColor.GREEN)
    assert green > red
    red, green, blue = SignalLight().next(LightColor.YELLOW)
    assert min(red, green) > blue
    red, green, blue = SignalLight().next(LightColor.RED)
    assert red > max(green, blue)
