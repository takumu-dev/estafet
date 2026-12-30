"""Finds the areas that a part visits on its way through the factory."""

from collections.abc import Sequence
from dataclasses import dataclass

from estafet_common.run_file import EndPlaceType

from estafet_launcher.input_files import (
    AreaEntry,
    DeviceEntry,
    Factory,
    RouteEntry,
    Scenario,
    TypeEntry,
)
from estafet_launcher.storage_rack import rack_refusal


@dataclass(frozen=True, slots=True)
class NoWay:
    """Why the parts of a type cannot do their route, with one sentence for each problem."""

    problems: tuple[str, ...]


def _machine_type(step: str) -> str:
    return step.split("/", maxsplit=1)[0]


def _has_places(area: AreaEntry, kind: EndPlaceType) -> bool:
    if kind == "storage":
        return area.storage is not None
    return any(row.type == kind for row in area.places)


def start_areas(route: RouteEntry, factory: Factory) -> list[str]:
    """Return the areas where the parts of a type can start.

    Only an area with a place of the correct type is possible. The areas with all machines of the
    route are the best ones, because no vehicle is necessary. Without such an area, a part starts at
    its first machine. The list has all possible areas when there is no such machine: the check of
    the way then gives the reason.
    """
    possible = [name for name, area in factory.areas.items() if _has_places(area, route.start)]
    needed = [_machine_type(step) for step in route.steps]
    machines = {
        name: {machine.type for machine in factory.areas[name].machines} for name in possible
    }
    complete = [name for name, types in machines.items() if types.issuperset(needed)]
    first = [name for name, types in machines.items() if needed and needed[0] in types]
    return complete or first or possible


def _refusals(kind: TypeEntry, devices: Sequence[DeviceEntry]) -> str | None:
    """Return why no device accepts a part type, or None if one of them does."""
    refusals = {device.name: device.accepts.refusal(kind) for device in devices}
    if None in refusals.values():
        return None
    return "; ".join(f"{name}: {reason}" for name, reason in refusals.items())


class _Search:
    """Follows the route of one part type. The planner of the scheduler has the same rules."""

    def __init__(self, type_name: str, factory: Factory, kind: TypeEntry) -> None:
        self._type_name = type_name
        self._factory = factory
        self._kind = kind

    def arm_problem(self, area: str) -> str | None:
        """Return why the arm of an area cannot take the part."""
        reason = _refusals(self._kind, [self._factory.areas[area].arm])
        if reason is None:
            return None
        return f"No arm in the area {area} accepts the part type {self._type_name} ({reason})."

    def rack_problem(self, area: str) -> str | None:
        """Return why the storage robot of an area cannot take the part, or None if it can."""
        storage = self._factory.areas[area].storage
        if storage is None:
            return f"The area {area} has no storage rack."
        reason = storage.robot.accepts.refusal(self._kind) or rack_refusal(self._kind)
        if reason is None:
            return None
        return (
            f"The storage rack in the area {area} does not accept the part type "
            f"{self._type_name} ({storage.robot.name}: {reason})."
        )

    def last_area(self, area: str, end: EndPlaceType) -> str | NoWay:
        """Return the area where the part ends. It stays in its area when this is possible."""
        # Vehicles take a part only to a rack or to the bay, and not to a waiting place.
        if end == "waiting":
            return area
        reachable = [
            name for name in self._reachable(area) if _has_places(self._factory.areas[name], end)
        ]
        if not reachable:
            where = "The factory" if self._factory.vehicles else f"The area {area}"
            what = "storage rack" if end == "storage" else "bay"
            return NoWay((f"{where} has no {what} for the part type {self._type_name}.",))
        problems = [
            (self.rack_problem(name) if end == "storage" else None) or self.arm_problem(name)
            for name in reachable
        ]
        if None in problems:
            return reachable[problems.index(None)]
        return NoWay(tuple(problem for problem in problems if problem is not None))

    def _reachable(self, area: str) -> list[str]:
        """Return the areas where the part can go, with its own area first."""
        # Without vehicles, a part cannot leave its area.
        others = [name for name in self._factory.areas if name != area]
        return [area, *others] if self._factory.vehicles else [area]

    def next_area(self, area: str, machine_type: str) -> str | NoWay:
        """Return the area of the next step. The part stays in its area when this is possible."""
        reachable = self._reachable(area)
        where = "The factory" if self._factory.vehicles else f"The area {area}"
        machines = {
            name: [
                machine
                for machine in self._factory.areas[name].machines
                if machine.type == machine_type
            ]
            for name in reachable
        }
        if not any(machines.values()):
            return NoWay(
                (f"{where} has no {machine_type} machine for the part type {self._type_name}.",)
            )
        accepting = [
            name
            for name, devices in machines.items()
            if devices and _refusals(self._kind, devices) is None
        ]
        if not accepting:
            reason = _refusals(self._kind, [device for row in machines.values() for device in row])
            place = "the factory" if self._factory.vehicles else f"the area {area}"
            problem = (
                f"No {machine_type} machine in {place} accepts the part type "
                f"{self._type_name} ({reason})."
            )
            return NoWay((problem,))
        problems = [self.arm_problem(name) for name in accepting]
        if None in problems:
            return accepting[problems.index(None)]
        return NoWay(tuple(problem for problem in problems if problem is not None))


def way(type_name: str, start: str, factory: Factory, scenario: Scenario) -> list[str] | NoWay:
    """Return the areas at the start, of each step and at the end, or all reasons against it."""
    route = scenario.routes[type_name]
    search = _Search(type_name, factory, scenario.types[type_name])
    # The same reason can come from the start and from a step.
    problems = dict.fromkeys(filter(None, [search.arm_problem(start)]))
    if route.start == "storage" and (reason := search.rack_problem(start)):
        problems[reason] = None
    areas = [start]
    for step in route.steps:
        area = search.next_area(areas[-1], _machine_type(step))
        if isinstance(area, NoWay):
            problems |= dict.fromkeys(area.problems)
        else:
            areas.append(area)
    end = search.last_area(areas[-1], route.end)
    if isinstance(end, NoWay):
        problems |= dict.fromkeys(end.problems)
    else:
        areas.append(end)
    return NoWay(tuple(problems)) if problems else areas
