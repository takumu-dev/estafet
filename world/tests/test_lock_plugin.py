"""The commands to the plugin that makes the locks, and its state, without Gazebo."""

from collections.abc import Callable
from pathlib import Path

import pytest
from estafet_api.part_locks_pb2 import ClosedLock, ClosedLocks, CloseLock, LockCommand, OpenLock
from estafet_common.run_file import RunFile, read_run_file
from estafet_world.lock_plugin import LockPlugin

EXAMPLES = Path(__file__).parents[2] / "api/run-file"


class FakePlugin:
    """Is a node of Gazebo Transport and the plugin at the same time."""

    def __init__(self) -> None:
        self.is_connected = True
        self.commands: list[LockCommand] = []
        self._receivers: list[Callable[[ClosedLocks], None]] = []

    def advertise(self, topic: str, message_type: type[LockCommand], /) -> FakePlugin:
        assert (topic, message_type) == ("/locks/command", LockCommand)
        return self

    def subscribe(
        self, message_type: type[ClosedLocks], topic: str, receive: Callable[[ClosedLocks], None], /
    ) -> None:
        assert (topic, message_type) == ("/locks/state", ClosedLocks)
        self._receivers.append(receive)

    def publish(self, message: LockCommand, /) -> None:
        self.commands.append(message)

    def has_connections(self) -> bool:
        return self.is_connected

    def tell(self, *locks: tuple[str, str]) -> None:
        """Send the state with these holders and parts."""
        state = ClosedLocks(locks=[ClosedLock(holder=holder, part=part) for holder, part in locks])
        for receive in self._receivers:
            receive(state)


@pytest.fixture
def plugin() -> FakePlugin:
    return FakePlugin()


@pytest.fixture
def locks(plugin: FakePlugin) -> LockPlugin:
    run = read_run_file(EXAMPLES / "example-with-vehicles.json")
    assert isinstance(run, RunFile)
    return LockPlugin(plugin, run)


@pytest.mark.parametrize(
    ("holder", "link"), [("arm-1", "palm"), ("vehicle-1", "body"), ("rack", "body")]
)
def test_the_command_that_closes_a_lock_has_the_link_of_the_holder(
    plugin: FakePlugin, locks: LockPlugin, holder: str, link: str
) -> None:
    locks.close(holder, "B1")

    close = CloseLock(holder=holder, holder_link=link, part="B1")
    assert plugin.commands == [LockCommand(close=close)]


def test_the_command_that_opens_a_lock_has_the_holder_and_the_part(
    plugin: FakePlugin, locks: LockPlugin
) -> None:
    locks.open("arm-1", "B1")

    assert plugin.commands == [LockCommand(open=OpenLock(holder="arm-1", part="B1"))]


def test_a_lock_is_closed_only_when_the_plugin_says_so(
    plugin: FakePlugin, locks: LockPlugin
) -> None:
    locks.close("arm-1", "B1")
    assert not locks.is_closed("arm-1", "B1")

    plugin.tell(("arm-1", "B1"), ("rack", "A1"))
    assert locks.is_closed("arm-1", "B1")
    assert not locks.is_closed("rack", "B1")

    plugin.tell(("rack", "A1"))
    assert not locks.is_closed("arm-1", "B1")


def test_the_locks_are_ready_when_the_messages_go_in_both_directions(
    plugin: FakePlugin, locks: LockPlugin
) -> None:
    assert not locks.are_ready()

    plugin.tell()
    assert locks.are_ready()

    plugin.is_connected = False
    assert not locks.are_ready()
