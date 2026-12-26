"""What each Python program does at its start and at its stop."""

import asyncio
import json
import logging
import signal
from datetime import UTC, datetime
from pathlib import Path

# The Compose file tells Docker to look for this file. It is in a private folder of the container.
READY_FILE = Path("/tmp/ready")  # noqa: S108 - see above
# A record can have these fields. They let people find all lines about one part or one order.
_FIELDS = ("part", "order")


class _JsonLines(logging.Formatter):
    """Writes one JSON object for each record."""

    def __init__(self, program: str, run: str) -> None:
        super().__init__()
        self._program = program
        self._run = run

    def format(self, record: logging.LogRecord) -> str:
        line = {
            "time": datetime.fromtimestamp(record.created, UTC).isoformat(timespec="milliseconds"),
            "level": record.levelname.lower(),
            "program": self._program,
            "run": self._run,
        }
        line |= {name: getattr(record, name) for name in _FIELDS if hasattr(record, name)}
        line["message"] = record.getMessage()
        if record.exc_info:
            line["error"] = self.formatException(record.exc_info)
        return json.dumps(line, ensure_ascii=False)


def start_log(program: str, run: str) -> None:
    """Write each log record as one JSON line with the name of the program and the run."""
    handler = logging.StreamHandler()
    handler.setFormatter(_JsonLines(program, run))
    logging.basicConfig(level=logging.INFO, handlers=[handler], force=True)


def stop_event() -> asyncio.Event:
    """Return an event that becomes set when the user or Docker stops the program."""
    event = asyncio.Event()
    loop = asyncio.get_running_loop()
    for number in (signal.SIGTERM, signal.SIGINT):
        loop.add_signal_handler(number, event.set)
    return event
