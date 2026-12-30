"""The problems that a person makes during a run."""

from pathlib import Path

from estafet_common.run_file import RunFile, read_run_file
from estafet_world.delays import DelayKind, Delays, DelayState, DeviceIsLate, delay_kinds_of
from estafet_world.refusals import UnknownName

WITH_VEHICLES = Path(__file__).parents[2] / "api/run-file/example-with-vehicles.json"
SLOW = DelayKind("slow", 180.0)
STOPPED = DelayKind("stopped", 60.0)


class Run:
    """The delays of a run, with a clock that the test changes."""

    def __init__(self) -> None:
        self.now = 10.0
        self.delays = Delays({"cnc-1": SLOW, "vehicle-1": STOPPED}, lambda: self.now)

    def state(self) -> DelayState:
        return self.delays.all()[-1].state_at(self.now)


def test_each_machine_can_be_slow_and_each_vehicle_can_stop() -> None:
    run = read_run_file(WITH_VEHICLES)
    assert isinstance(run, RunFile)

    kinds = delay_kinds_of(run)

    assert {name: kinds[name] for name in ("inspection-1", "vehicle-1")} == {
        "inspection-1": SLOW,
        "vehicle-1": STOPPED,
    }
    assert len(kinds) == len(run.machines) + len(run.vehicles)


def test_a_device_without_a_problem_is_not_late() -> None:
    assert Run().delays.start_or_continue("cnc-1") == 0


def test_a_delay_waits_until_the_device_comes_to_it() -> None:
    run = Run()
    run.delays.add("cnc-1")
    run.now = 500.0
    assert run.state() is DelayState.WAITING

    assert run.delays.start_or_continue("cnc-1") == 180
    assert run.state() is DelayState.ACTIVE
    run.now = 679.0
    assert run.delays.start_or_continue("cnc-1") == 1
    run.now = 680.0
    assert run.delays.start_or_continue("cnc-1") == 0
    assert run.state() is DelayState.ENDED


def test_a_problem_changes_only_its_own_device() -> None:
    run = Run()
    run.delays.add("cnc-1")

    assert run.delays.start_or_continue("vehicle-1") == 0
    assert run.state() is DelayState.WAITING


def test_a_device_has_one_problem_at_a_time() -> None:
    run = Run()
    run.delays.add("cnc-1")
    assert run.delays.add("cnc-1") == DeviceIsLate("cnc-1")
    run.delays.start_or_continue("cnc-1")
    run.now += 179
    assert run.delays.add("cnc-1") == DeviceIsLate("cnc-1")
    run.now += 1

    run.delays.add("vehicle-1")
    run.delays.add("cnc-1")

    problems = [(delay.number, delay.device, delay.reported_at) for delay in run.delays.all()]
    assert problems == [(1, "cnc-1", 10.0), (2, "vehicle-1", 190.0), (3, "cnc-1", 190.0)]


def test_an_unknown_device_gets_no_problem() -> None:
    run = Run()

    assert run.delays.add("arm-1") == UnknownName("device", "arm-1")
    assert run.delays.start_or_continue("arm-1") == UnknownName("device", "arm-1")
    assert run.delays.all() == ()
