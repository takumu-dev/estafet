"""Makes the Python code of the APIs with protobuf messages from the definitions in api/."""

import shutil
import subprocess
import sys
from pathlib import Path
from typing import Any

from hatchling.builders.hooks.plugin.interface import BuildHookInterface

# The folder in api/, and the name of its definition.
DEFINITIONS = (
    ("arm-grpc", "arm"),
    ("clock", "clock"),
    ("part-locks", "part_locks"),
    ("world", "world"),
)


class GrpcBuildHook(BuildHookInterface[Any]):
    """Runs the protobuf compiler before the package is built."""

    def initialize(self, _version: str, _build_data: dict[str, Any]) -> None:
        """Write the modules into the package folder."""
        root = Path(self.root)
        api = (root / "../../api").resolve()
        for folder, name in DEFINITIONS:
            command = [
                sys.executable,
                "-m",
                "grpc_tools.protoc",
                # The virtual folder gives the generated imports the name of this package.
                f"--proto_path=estafet_api={api / folder}",
                f"--python_out={root / 'src'}",
                f"--grpc_python_out={root / 'src'}",
                f"--mypy_out={root / 'src'}",
                f"--mypy_grpc_out={root / 'src'}",
                f"--plugin=protoc-gen-mypy={shutil.which('protoc-gen-mypy')}",
                f"--plugin=protoc-gen-mypy_grpc={shutil.which('protoc-gen-mypy_grpc')}",
                f"estafet_api/{name}.proto",
            ]
            subprocess.run(command, check=True)  # noqa: S603 - the command has only fixed parts
