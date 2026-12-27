"""Finds the areas that a part visits on its way through the factory."""

from collections.abc import Sequence
from dataclasses import dataclass

from estafet_launcher.input_files import DeviceEntry, Factory, RouteEntry, Scenario, TypeEntry


@dataclass(frozen=True, slots=True)
class NoWay:
    """Why the parts of a type cannot do their route, with one sentence for each problem."""

    problems: tuple[str, ...]


def _machine_type(step: str) -> str:
    return step.split("/", maxsplit=1)[0]


def start_areas(route: RouteEntry, factory: Factory) -> list[str]:
    """Return the areas where the parts of a type can start.

    The areas with all machines of the route are the best ones, because no vehicle is necessary.
    Without such an area, a part starts at its first machine. The list has all areas when there is
    no such machine: the check of the way then gives the reason.
    """
    needed = [_machine_type(step) for step in route.steps]
    machines = {
        name: {machine.type for machine in area.machines} for name, area in factory.areas.items()
    }
    complete = [name for name, types in machines.items() if types.issuperset(needed)]
    first = [name for name, types in machines.items() if needed and needed[0] in types]
    return complete or first or list(factory.areas)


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

    def next_area(self, area: str, machine_type: str) -> str | NoWay:
        """Return the area of the next step. The part stays in its area when this is possible."""
        # Without vehicles, a part cannot leave its area.
        reachable = list(self._factory.areas) if self._factory.vehicles else [area]
        reachable.sort(key=lambda name: name != area)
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
    """Return the area at the start and the area of each step, or all reasons against this way."""
    search = _Search(type_name, factory, scenario.types[type_name])
    # The same reason can come from the start and from a step.
    problems = dict.fromkeys(filter(None, [search.arm_problem(start)]))
    areas = [start]
    for step in scenario.routes[type_name].steps:
        area = search.next_area(areas[-1], _machine_type(step))
        if isinstance(area, NoWay):
            problems |= dict.fromkeys(area.problems)
        else:
            areas.append(area)
    return NoWay(tuple(problems)) if problems else areas
