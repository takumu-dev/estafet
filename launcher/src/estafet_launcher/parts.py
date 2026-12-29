"""Puts the parts of a scenario into the places of a factory."""

from collections.abc import Iterable

from estafet_common.run_file import Part, Place, Step

from estafet_launcher.arrivals import arrival_times
from estafet_launcher.input_files import Factory, FileProblems, Scenario
from estafet_launcher.ways import start_areas


def _step(text: str) -> Step:
    machine_type, number = text.split("/")
    return Step(machine_type, int(number))


def parts_of(
    scenario: Scenario, factory: Factory, places: Iterable[Place]
) -> tuple[Part, ...] | FileProblems:
    """Return all parts of a run with their places at the start, or why there is no such place."""
    problems = [
        f"The part type {name} has no {what}."
        for name in scenario.parts
        for what, known in (("route", scenario.routes), ("shape", scenario.types))
        if name not in known
    ]
    if problems:
        return FileProblems(tuple(problems))
    arrivals = arrival_times(scenario)
    if isinstance(arrivals, FileProblems):
        return arrivals

    free = list(places)
    parts = []
    areas_for = {name: start_areas(scenario.routes[name], factory) for name in scenario.parts}
    # A part type with only one possible area comes first, so that no other type takes its places.
    for type_name in sorted(scenario.parts, key=lambda name: (len(areas_for[name]), name)):
        count, areas = scenario.parts[type_name], areas_for[type_name]
        kind, route = scenario.types[type_name], scenario.routes[type_name]
        for number in range(1, count + 1):
            start = next(
                (place for place in free if place.type == route.start and place.area in areas),
                None,
            )
            if start is None:
                return FileProblems((f"The factory has not enough {route.start} places.",))
            free.remove(start)
            name = f"{type_name}{number}"
            parts.append(
                Part(
                    name=name,
                    type=type_name,
                    shape=kind.shape,
                    length=kind.size[0],
                    width=kind.size[1],
                    height=kind.size[2],
                    material=kind.material,
                    mass=kind.mass,
                    start=start.name,
                    steps=tuple(_step(text) for text in route.steps),
                    end_type=route.end,
                    arrival=arrivals.get(name),
                )
            )
    return tuple(parts)
