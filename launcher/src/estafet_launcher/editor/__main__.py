"""Starts the visual editor. Only its page needs it, so it has no scheduler and no 3D world."""

import argparse
import contextlib
import signal
import sys
from pathlib import Path

from estafet_launcher.editor.server import EditorServer

_PORT = 8080


def main(arguments: list[str] | None = None) -> int:
    """Give the web page to the browser until the user stops the program."""
    parser = argparse.ArgumentParser(prog="estafet-factory-editor", description=__doc__)
    parser.add_argument("--root", type=Path, required=True, help="the folder of the repository")
    parser.add_argument("--page", type=Path, required=True, help="the folder of the web page")
    parser.add_argument("--url", required=True, help="the address of the web page for the user")
    options = parser.parse_args(arguments)
    # Docker stops a program with this signal, and Ctrl+C sends the other one.
    signal.signal(signal.SIGTERM, signal.default_int_handler)
    # The port is open only in the container. The start command opens it for this computer.
    address = ("0.0.0.0", _PORT)  # noqa: S104 - see above
    with (
        contextlib.suppress(KeyboardInterrupt),
        EditorServer(options.root, options.page, address) as server,
    ):
        print(  # noqa: T201 - this is the output of the command
            f"The factory editor is ready: {options.url}  Ctrl+C stops it."
        )
        server.serve_forever()
    return 0


if __name__ == "__main__":
    sys.exit(main())
