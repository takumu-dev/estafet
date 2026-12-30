"""The run shows how fast the 3D world was."""

import logging

import pytest
from estafet_common import RunClock
from estafet_world.speed import SpeedReport


class _RealTime:
    """The clock of the computer. The test moves it."""

    def __init__(self) -> None:
        self.now = 100.0

    def __call__(self) -> float:
        return self.now


def test_the_reports_have_the_last_and_the_average_speed(caplog: pytest.LogCaptureFixture) -> None:
    caplog.set_level(logging.INFO)
    clock, real_time = RunClock(), _RealTime()
    report = SpeedReport(clock, 2.0, real_time)

    real_time.now += 10
    clock.advance_to(20.0)
    report.show_last()
    real_time.now += 10
    clock.advance_to(39.2)
    report.show_last()
    report.show_average()

    assert caplog.messages == [
        "The speed of the 3D world is 2.000, and the setting is 2.",
        "The speed of the 3D world is 1.920, and the setting is 2.",
        "The average speed of the 3D world was 1.960, and the setting is 2.",
    ]


def test_a_slow_computer_is_a_warning(caplog: pytest.LogCaptureFixture) -> None:
    clock, real_time = RunClock(), _RealTime()
    report = SpeedReport(clock, 2.0, real_time)

    real_time.now += 10
    clock.advance_to(15.0)
    report.show_last()

    assert caplog.messages[-1].startswith("The computer is too slow for this setting")
