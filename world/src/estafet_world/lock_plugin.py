"""The connection with the Gazebo plugin that makes the locks.

The messages are in api/part-locks/part_locks.proto.
"""

from collections.abc import Callable
from typing import Protocol

from estafet_api.part_locks_pb2 import ClosedLocks, LockCommand
from estafet_common.part_locks import holder_links
from estafet_common.run_file import RunFile


class Publisher(Protocol):
    """Sends the messages of one topic of Gazebo."""

    def publish(self, message: LockCommand, /) -> object:
        """Send a message."""

    def has_connections(self) -> bool:
        """Tell if a program gets the messages."""


class Node(Protocol):
    """The functions of a node of Gazebo Transport that the locks need."""

    def advertise(self, topic: str, message_type: type[LockCommand], /) -> Publisher:
        """Open a topic for messages of one type."""

    def subscribe(
        self, message_type: type[ClosedLocks], topic: str, receive: Callable[[ClosedLocks], None], /
    ) -> object:
        """Call a function with each message of a topic."""


class LockPlugin:
    """Sends the commands for the locks, and knows which locks are closed."""

    def __init__(self, node: Node, run: RunFile) -> None:
        """Connect to the plugin."""
        self._links = holder_links(run)
        # The holder of each locked part. None is before the first message of the plugin.
        self._holders: dict[str, str] | None = None
        self._commands = node.advertise("/locks/command", LockCommand)
        node.subscribe(ClosedLocks, "/locks/state", self._on_state)

    def are_ready(self) -> bool:
        """Tell if the plugin gets the commands, and if its state comes back."""
        return self._holders is not None and self._commands.has_connections()

    def close(self, holder: str, part: str) -> None:
        """Lock a part to an object that can hold it."""
        command = LockCommand()
        command.close.holder = holder
        command.close.holder_link = self._links[holder]
        command.close.part = part
        self._commands.publish(command)

    def open(self, holder: str, part: str) -> None:
        """Release a part."""
        command = LockCommand()
        command.open.holder = holder
        command.open.part = part
        self._commands.publish(command)

    def is_closed(self, holder: str, part: str) -> bool:
        """Tell if the plugin locked the part to this object."""
        return self._holders is not None and self._holders.get(part) == holder

    def _on_state(self, message: ClosedLocks) -> None:
        # Gazebo calls this from its own thread, so it only replaces the value.
        self._holders = {lock.part: lock.holder for lock in message.locks}
