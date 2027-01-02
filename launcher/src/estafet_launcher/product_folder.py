"""The folder with the products files. Each file says what a factory can make, and how."""

from collections import Counter
from collections.abc import Iterator
from pathlib import Path

from estafet_launcher.input_files import (
    Factory,
    FileProblems,
    Products,
    Scenario,
    WrongValue,
    problems_in,
    read_products,
)


def _wrong_parts(products: Products) -> Iterator[WrongValue]:
    for name, part in products.parts.items():
        if part.material not in products.materials:
            yield WrongValue(f"$.parts.{name}.from", f"There is no material {part.material}.")
        for index, step in enumerate(part.steps):
            machine_type, number = step.split("/")
            if number not in products.programs.get(machine_type, {}):
                yield WrongValue(f"$.parts.{name}.steps[{index}]", f"There is no program {step}.")


def _wrong_products(products: Products) -> Iterator[WrongValue]:
    for name, product in products.products.items():
        if name in products.parts:
            yield WrongValue(f"$.products.{name}", f"There is also a part with the name {name}.")
        for part in product.parts:
            if part not in products.parts:
                yield WrongValue(f"$.products.{name}.parts.{part}", f"There is no part {part}.")


def _wrong_time_limits(products: Products) -> Iterator[WrongValue]:
    pairs = Counter[tuple[str, str]]()
    for index, limit in enumerate(products.time_limits):
        path = f"$.time_limits[{index}]"
        pair = limit.after, limit.before
        if pair in pairs:
            text = f"There is already a time limit from {limit.after} to {limit.before}."
            yield WrongValue(path, text)
        pairs[pair] += 1
        for field, machine_type in (("after", limit.after), ("before", limit.before)):
            if machine_type not in products.programs:
                text = f"There are no programs for the machine type {machine_type}."
                yield WrongValue(f"{path}.{field}", text)
        if limit.maximum < limit.planned:
            text = (
                f"The maximum of {limit.maximum:g} s is less than the planned {limit.planned:g} s."
            )
            yield WrongValue(f"{path}.maximum", text)


class ProductFolder:
    """Reads the products files, and checks that all names in a file fit together.

    It reads each file one time. Use a new object to see a later change of a file.
    """

    def __init__(self, root: Path) -> None:
        """Use the folder of the repository."""
        self._folder = root / "products"
        self._api_folder = root / "api"
        self._files = dict[str, Products | FileProblems]()

    def read(self, name: str) -> Products | FileProblems:
        """Return the contents of a products file, or all that is wrong in it."""
        if name not in self._files:
            self._files[name] = self._checked(name)
        return self._files[name]

    def _checked(self, name: str) -> Products | FileProblems:
        path = self._folder / f"{name}.yaml"
        products = read_products(path, self._api_folder)
        if isinstance(products, FileProblems):
            return products
        wrong = [
            *_wrong_parts(products),
            *_wrong_products(products),
            *_wrong_time_limits(products),
        ]
        return problems_in(path.name, wrong) if wrong else products

    def products_of(self, factory: Factory) -> Products | FileProblems | None:
        """Return what a factory makes, or None when the factory file does not say it."""
        return None if factory.products is None else self.read(factory.products)

    def products_for(self, scenario: Scenario, factory: Factory) -> Products | FileProblems:
        """Return the products of a run. Those of the scenario replace those of the factory."""
        products = self.products_of(factory)
        # A wrong name in the factory file is an error, also when this scenario does not use it.
        if isinstance(products, FileProblems):
            return products
        if scenario.products is not None:
            return self.read(scenario.products)
        if products is not None:
            return products
        problem = (
            f"{scenario.file} must have the field products, because the factory file does not "
            "have it."
        )
        return FileProblems((problem,))
