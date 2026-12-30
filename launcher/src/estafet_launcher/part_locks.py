"""The locks of the objects that can hold parts. See estafet_common.part_locks."""

from dataclasses import dataclass

from estafet_common.part_locks import lock_topics

from estafet_launcher.shapes import system


@dataclass(frozen=True, slots=True)
class PartLocks:
    """Makes the locks for all parts of a run."""

    parts: tuple[str, ...]

    def of(self, holder: str, link: str = "body") -> str:
        """Return a lock for each part, for the model of the object that holds it.

        A lock is open until the world program closes it. It then keeps the part where it is.
        """
        return "".join(self._lock(holder, link, part) for part in self.parts)

    def _lock(self, holder: str, link: str, part: str) -> str:
        topics = lock_topics(holder, part)
        return system(
            "detachable-joint",
            "DetachableJoint",
            f"<parent_link>{link}</parent_link><child_model>{part}</child_model>"
            "<child_link>body</child_link><initial_attach>false</initial_attach>"
            f"<attach_topic>{topics.close}</attach_topic><detach_topic>{topics.open}</detach_topic>"
            f"<output_topic>{topics.state}</output_topic>",
        )
