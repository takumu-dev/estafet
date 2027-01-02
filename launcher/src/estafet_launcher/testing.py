"""A copy of the files that people can change, for the tests of the start command."""

import shutil
from pathlib import Path
from typing import Any

import yaml
from estafet_common.run_file import RunFile, read_run_file

from estafet_launcher.__main__ import main

_REPOSITORY = Path(__file__).parents[3]
_FACTORY = "factories/small.yaml"


class FactoryFiles:
    """The small factory, one scenario and its products. A test changes them before the start."""

    def __init__(self, folder: Path, scenario: str) -> None:
        """Copy the files into an empty folder."""
        for name in ("api", "factories", "products", "scenarios"):
            shutil.copytree(_REPOSITORY / name, folder / name)
        self._folder = folder
        self._scenario_name = scenario
        self._scenario_file = f"scenarios/{scenario}.yaml"
        self.factory = self._read(_FACTORY)
        self.scenario = self._read(self._scenario_file)
        products = self.scenario.get("products", self.factory["products"])
        self._products_file = f"products/{products}.yaml"
        self.products = self._read(self._products_file)

    def start(self) -> int:
        """Write the files, and return the exit code of the start command."""
        for name, content in (
            (_FACTORY, self.factory),
            (self._scenario_file, self.scenario),
            (self._products_file, self.products),
        ):
            # The parts of a run have the sequence of the products file, so no sort here.
            text = yaml.safe_dump(content, sort_keys=False)
            (self._folder / name).write_text(text, encoding="utf-8")
        options = (f"--root={self._folder}", f"--output={self._folder}/run")
        return main([self._scenario_name, *options, "--run=r", "--version=0"])

    def run(self) -> RunFile:
        """Return the run file that the start command wrote."""
        run = read_run_file(self._folder / "run/run.json")
        assert isinstance(run, RunFile)  # noqa: S101 - only tests use this class
        return run

    def _read(self, name: str) -> dict[str, Any]:
        content: dict[str, Any] = yaml.safe_load((self._folder / name).read_text(encoding="utf-8"))
        return content
