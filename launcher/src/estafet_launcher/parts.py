"""Puts the parts of a scenario into the places of a factory."""

from collections.abc import Iterable, Sequence

from estafet_common.run_file import Part, Place, Step

from estafet_launcher.input_files import Factory, FileProblems
from estafet_launcher.orders import OrderedPart
from estafet_launcher.ways import start_areas


def _step(text: str) -> Step:
    machine_type, number = text.split("/")
    return Step(machine_type, int(number))


def _part(ordered: OrderedPart, start: Place) -> Part:
    route, piece = ordered.route, ordered.route.piece
    return Part(
        name=ordered.name,
        type=route.part_type,
        shape=piece.shape,
        length=piece.size[0],
        width=piece.size[1],
        height=piece.size[2],
        material=piece.material,
        mass=piece.mass,
        start=start.name,
        steps=tuple(_step(text) for text in route.steps),
        end_type=route.end,
        arrival=ordered.arrival,
        is_spare=ordered.is_spare,
    )


def parts_of(
    ordered: Sequence[OrderedPart], factory: Factory, places: Iterable[Place]
) -> tuple[Part, ...] | FileProblems:
    """Return all parts of a run with their places at the start, or why there is no such place."""
    free = list(places)
    parts = []
    areas_for = {part.route: start_areas(part.route, factory) for part in ordered}
    # A part with only one possible area comes first, so that no other part takes its places. The
    # spare parts come last, so that the other parts have the same places as without them.
    for part in sorted(ordered, key=lambda part: (part.is_spare, len(areas_for[part.route]))):
        kind = part.route.start
        areas = areas_for[part.route]
        start = next((place for place in free if place.type == kind and place.area in areas), None)
        if start is None:
            return FileProblems((f"The factory has not enough {kind} places.",))
        free.remove(start)
        parts.append(_part(part, start))
    return tuple(parts)
