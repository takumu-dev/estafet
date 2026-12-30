"""Puts the parts of a scenario into the places of a factory."""

from collections.abc import Iterable
from itertools import product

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
    type_names = {**scenario.parts, **scenario.spare_parts}.keys()
    problems = [
        f"The part type {name} has no {what}."
        for name in type_names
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
    areas_for = {name: start_areas(scenario.routes[name], factory) for name in type_names}
    # A part type with only one possible area comes first, so that no other type takes its places.
    order = sorted(type_names, key=lambda name: (len(areas_for[name]), name))
    # The spare parts come last, so that the other parts have the same places as without them.
    for is_spare, type_name in product((False, True), order):
        areas = areas_for[type_name]
        kind, route = scenario.types[type_name], scenario.routes[type_name]
        names_of = scenario.spare_part_names if is_spare else scenario.part_names
        for name in names_of(type_name):
            start = next(
                (place for place in free if place.type == route.start and place.area in areas),
                None,
            )
            if start is None:
                return FileProblems((f"The factory has not enough {route.start} places.",))
            free.remove(start)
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
                    is_spare=is_spare,
                )
            )
    return tuple(parts)
