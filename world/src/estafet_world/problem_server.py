"""Lets the web page make problems during a run. See api/problems/openapi.yaml."""

import json
from collections.abc import Iterator
from contextlib import contextmanager
from http import HTTPStatus
from http.server import ThreadingHTTPServer
from threading import Thread

from estafet_common.local_http import JSON_TYPE, HttpRefusal, LocalRequestHandler

from estafet_world.delays import Delay, Delays, DeviceIsLate
from estafet_world.refusals import UnknownName

_PROBLEMS = "/problems"


def _as_json(delay: Delay, now: float) -> dict[str, object]:
    return {
        "number": delay.number,
        "device": delay.device,
        "kind": delay.kind.name,
        "seconds": delay.kind.seconds,
        "reportedAt": delay.reported_at,
        "startedAt": delay.started_at,
        "state": delay.state_at(now),
    }


class _Handler(LocalRequestHandler):
    """Answers one request."""

    server: ProblemServer

    def do_GET(self) -> None:
        """Send all problems of the run."""
        if refusal := self._check():
            self._refuse(refusal)
            return
        delays = self.server.delays
        now = delays.now
        possible = [
            {"device": device, "kind": kind.name, "seconds": kind.seconds}
            for device, kind in delays.kinds.items()
        ]
        problems = [_as_json(delay, now) for delay in delays.all()]
        self._send(HTTPStatus.OK, {"possible": possible, "problems": problems})

    def do_POST(self) -> None:
        """Make a new problem."""
        delay = self._check() or self._add()
        if isinstance(delay, HttpRefusal):
            self._refuse(delay)
            return
        self._send(HTTPStatus.CREATED, _as_json(delay, self.server.delays.now))

    def _check(self) -> HttpRefusal | None:
        if refusal := self.wrong_host() or self.other_page():
            return refusal
        if self.address() != _PROBLEMS:
            return HttpRefusal(HTTPStatus.NOT_FOUND, "There is no such address.")
        return None

    def _add(self) -> Delay | HttpRefusal:
        match self.read_json():
            case HttpRefusal() as refusal:
                return refusal
            case {"device": str(device), **others} if not others:
                result = self.server.delays.add(device)
            case _:
                return HttpRefusal(
                    HTTPStatus.BAD_REQUEST, "The request must have only the name of a device."
                )
        match result:
            case UnknownName(_, name):
                reason = f"The run has no machine and no vehicle {name!r}."
                return HttpRefusal(HTTPStatus.NOT_FOUND, reason)
            case DeviceIsLate(name):
                return HttpRefusal(HTTPStatus.CONFLICT, f"The device {name} has a problem now.")
            case Delay():
                return result

    def _refuse(self, refusal: HttpRefusal) -> None:
        self._send(refusal.status, {"message": refusal.reason})

    def _send(self, status: HTTPStatus, content: object) -> None:
        self.send_content(status, JSON_TYPE, json.dumps(content).encode())


class ProblemServer(ThreadingHTTPServer):
    """The web server for the problems of a run."""

    daemon_threads = True

    def __init__(self, delays: Delays, address: tuple[str, int]) -> None:
        """Use the delays of the run, and an address."""
        self.delays = delays
        super().__init__(address, _Handler)

    @contextmanager
    def serving(self) -> Iterator[None]:
        """Answer the requests in a different thread during the block."""
        thread = Thread(target=self.serve_forever, daemon=True)
        thread.start()
        try:
            yield
        finally:
            self.shutdown()
            thread.join()
            self.server_close()
