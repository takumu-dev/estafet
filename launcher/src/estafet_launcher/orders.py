"""Makes the parts of a run from the orders and the stock of a scenario."""

from collections import Counter
from collections.abc import Iterator
from dataclasses import dataclass

from estafet_common.run_file import EndPlaceType

from estafet_launcher.input_files import (
    FileProblems,
    MaterialEntry,
    OrderEntry,
    Products,
    Scenario,
    WrongValue,
    problems_in,
)


@dataclass(frozen=True, slots=True)
class Route:
    """What a part must do: its steps, and the kind of place where it starts and ends."""

    part_type: str
    piece: MaterialEntry
    start: EndPlaceType
    steps: tuple[str, ...]
    end: EndPlaceType


@dataclass(frozen=True, slots=True)
class OrderedPart:
    """A part that an order needs."""

    name: str
    route: Route
    arrival: float | None
    """When the order arrives, or None when it is there at the start."""
    is_spare: bool


@dataclass(frozen=True, slots=True)
class _Line:
    """An order with its position in the scenario file."""

    path: str
    order: OrderEntry
    is_spare: bool


def _lines(scenario: Scenario) -> Iterator[_Line]:
    # The spare parts come last, so that the other parts have the same numbers as without them.
    for field, orders in (("orders", scenario.orders), ("spare_parts", scenario.spare_parts)):
        for index, order in enumerate(orders):
            yield _Line(f"$.{field}[{index}]", order, is_spare=field == "spare_parts")


def _unknown_names(scenario: Scenario, products: Products) -> Iterator[WrongValue]:
    for material in scenario.stock:
        if material not in products.materials:
            text = f"The file {products.file} has no material {material}."
            yield WrongValue(f"$.stock.{material}", text)
    for line in _lines(scenario):
        if products.parts_of(line.order.product) is None:
            text = f"The file {products.file} has no product {line.order.product}."
            yield WrongValue(f"{line.path}.product", text)


def _wrong_amounts(scenario: Scenario, products: Products) -> Iterator[WrongValue]:
    needed = Counter[str]()
    for line in _lines(scenario):
        for part_type, number in (products.parts_of(line.order.product) or {}).items():
            needed[products.parts[part_type].material] += number * line.order.quantity
    for material, pieces in needed.items():
        available = scenario.stock_of(material).count
        if pieces > available:
            text = f"The orders need {pieces} pieces of {material}, but the stock has {available}."
            yield WrongValue(f"$.stock.{material}", text)
    if all(order.time is not None for order in scenario.orders):
        yield WrongValue("$.orders", "No order is there at the start.")


def _mixed_destinations(scenario: Scenario, products: Products) -> Iterator[WrongValue]:
    """Find the spare parts of one type with two destinations. Nobody could select one of them."""
    destinations = dict[str, EndPlaceType]()
    for line in _lines(scenario):
        if not line.is_spare:
            continue
        for part_type in products.parts_of(line.order.product) or {}:
            first = destinations.setdefault(part_type, line.order.destination)
            if line.order.destination != first:
                text = (
                    f"The spare parts of the type {part_type} must all have the same destination, "
                    "because one button adds them."
                )
                yield WrongValue(f"{line.path}.destination", text)


def _parts(scenario: Scenario, products: Products) -> Iterator[OrderedPart]:
    numbers = Counter[str]()
    for line in _lines(scenario):
        order = line.order
        for part_type, number in (products.parts_of(order.product) or {}).items():
            part = products.parts[part_type]
            route = Route(
                part_type,
                products.materials[part.material],
                scenario.stock_of(part.material).place,
                part.steps,
                order.destination,
            )
            for _ in range(number * order.quantity):
                numbers[part_type] += 1
                name = f"{part_type}-{numbers[part_type]}"
                yield OrderedPart(name, route, order.time, line.is_spare)


def ordered_parts(scenario: Scenario, products: Products) -> tuple[OrderedPart, ...] | FileProblems:
    """Return the parts that all orders need, or all that is wrong in the orders and the stock.

    The parts have the sequence of the products file. The parts of one type have the sequence of the
    orders.
    """
    wrong = tuple(_unknown_names(scenario, products)) or (
        *_wrong_amounts(scenario, products),
        *_mixed_destinations(scenario, products),
    )
    if wrong:
        return problems_in(scenario.file, wrong)
    sequence = list(products.parts)
    parts = _parts(scenario, products)
    return tuple(sorted(parts, key=lambda part: sequence.index(part.route.part_type)))
