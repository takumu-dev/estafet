"""The world without 3D. It only knows which part is in which place."""

from estafet_common.run_file import RunFile

from estafet_world.refusals import PlaceIsFull, UnknownName


class CalculatedWorld:
    """The places of one run. The device programs say when a part is in a different place."""

    def __init__(self, run: RunFile) -> None:
        """Put each part into its first place."""
        # A vehicle that drives is also a place. In a dock, the part is in the place of the dock.
        names = [place.name for place in run.places] + [vehicle.name for vehicle in run.vehicles]
        self._places: dict[str, str | None] = dict.fromkeys(names)
        self._place_of: dict[str, str] = {}
        for part in run.parts:
            self._places[part.start] = part.name
            self._place_of[part.name] = part.start

    def put_part(self, part: str, place: str) -> UnknownName | PlaceIsFull | None:
        """Take a part from its place, and put it into a different one."""
        if part not in self._place_of:
            return UnknownName("part", part)
        if place not in self._places:
            return UnknownName("place", place)
        other = self._places[place]
        if other is not None and other != part:
            return PlaceIsFull(place, other)
        self._places[self._place_of[part]] = None
        self._places[place] = part
        self._place_of[part] = place
        return None

    def part_in_place(self, name: str) -> str | UnknownName | None:
        """Return the name of the part in a place."""
        if name not in self._places:
            return UnknownName("place", name)
        return self._places[name]
