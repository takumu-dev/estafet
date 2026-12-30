"""Puts the official definitions of the OPC UA types from api/ into the package."""

import shutil
from pathlib import Path
from typing import Any

from hatchling.builders.hooks.plugin.interface import BuildHookInterface


class NodesetBuildHook(BuildHookInterface[Any]):
    """Copies the files before the package is built, because the program reads them at its start."""

    def initialize(self, _version: str, _build_data: dict[str, Any]) -> None:
        """Replace the folder in the package."""
        root = Path(self.root)
        target = root / "src/estafet_frasmark_m5/nodesets"
        shutil.rmtree(target, ignore_errors=True)
        shutil.copytree(root / "../../api/cnc-opcua/nodesets", target)
