import itertools
import math

import pytest
from estafet_common.machine_movements import MACHINE_MOVEMENTS, Slide, Turn

FULL_TURN = 2 * math.pi


def test_a_slide_goes_from_stop_to_stop_and_then_back_to_its_start() -> None:
    slide = Slide("carriage", (0, 1, 0), speed=0.1, stops=(0.05, -0.05))

    assert list(itertools.islice(slide.targets(0.0), 5)) == [0.05, -0.05, 0.05, -0.05, 0.05]
    assert slide.rest(-0.02) == 0.0


def test_a_slide_with_one_stop_stays_there() -> None:
    assert list(Slide("head", (0, 0, 1), speed=0.5, stops=(-0.4,)).targets(0.0)) == [-0.4]


def test_a_turn_continues_in_one_direction() -> None:
    first, second = itertools.islice(Turn("tool", (0, 0, 1), speed=6.0).targets(3.0), 2)

    assert 3.0 < first < second


@pytest.mark.parametrize(
    ("position", "turns"),
    [(0.0, 0), (0.1, 1), (6.2, 1), (FULL_TURN, 1), (6.3, 2), (FULL_TURN * 9, 9)],
)
def test_a_turn_ends_where_the_part_looks_the_same_as_at_the_start(
    position: float, turns: int
) -> None:
    assert Turn("tool", (0, 0, 1), speed=6.0).rest(position) == pytest.approx(turns * FULL_TURN)


@pytest.mark.parametrize("machine_type", MACHINE_MOVEMENTS)
def test_each_part_of_a_machine_has_its_own_name(machine_type: str) -> None:
    names = [part.name for part in MACHINE_MOVEMENTS[machine_type]]

    assert len(names) == len(set(names))
