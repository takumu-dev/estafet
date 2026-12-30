"""Gives the web page of the editor and its API to a browser on this computer."""

import json
import mimetypes
import re
from collections.abc import Mapping
from dataclasses import dataclass
from http import HTTPStatus
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from typing import Any, cast, override

from estafet_launcher.editor.factory_editor import LARGEST_NUMBER, FactoryEditor
from estafet_launcher.editor.graphql_api import GraphQLApi

_API = "/graphql"
# The name of a web site can also point to this computer, and that site must not get data.
_THIS_COMPUTER = re.compile(r"(localhost|127\.0\.0\.1|\[::1\])(:\d+)?")
_JSON = "application/json"
# The standard factory has 5 kB.
_MAX_REQUEST_BYTES = 1_000_000
_TIMEOUT_SECONDS = 30


@dataclass(frozen=True, slots=True)
class _Request:
    """The GraphQL operation in a request."""

    query: str
    variables: dict[str, Any] | None


@dataclass(frozen=True, slots=True)
class _Refusal:
    """Why the server does not answer a request."""

    status: HTTPStatus
    reason: str


def _whole_number(text: str) -> int | float:
    """Read a whole number of a browser, which writes a large number in the same form."""
    number = int(text)
    return number if abs(number) <= LARGEST_NUMBER else float(text)


def _parse(body: bytes) -> _Request | _Refusal:
    try:
        content = json.loads(body, parse_int=_whole_number)
    except ValueError, RecursionError:
        return _Refusal(HTTPStatus.BAD_REQUEST, "The request is not JSON.")
    match content:
        case {"query": str(query), "variables": dict(variables)}:
            return _Request(query, cast("dict[str, Any]", variables))
        case {"query": str(query)}:
            return _Request(query, None)
        case _:
            return _Refusal(HTTPStatus.BAD_REQUEST, "The request has no GraphQL query.")


class _Handler(BaseHTTPRequestHandler):
    """Answers one request."""

    server: EditorServer
    timeout = _TIMEOUT_SECONDS

    def do_GET(self) -> None:
        """Send a file of the web page."""
        if refusal := self._wrong_host():
            self._refuse(refusal)
            return
        path = self._path()
        file = self.server.files.get(path)
        if file is None:
            self._refuse(_Refusal(HTTPStatus.NOT_FOUND, "There is no such file."))
            return
        self._send(HTTPStatus.OK, mimetypes.guess_type(path)[0] or "text/html", file)

    def do_POST(self) -> None:
        """Do an operation of the API."""
        request = self._read_request()
        if isinstance(request, _Refusal):
            self._refuse(request)
            return
        answer = self.server.api.answer(request.query, request.variables)
        self._send(HTTPStatus.OK, _JSON, json.dumps(answer).encode())

    def _read_request(self) -> _Request | _Refusal:
        if refusal := self._wrong_host() or self._other_page():
            return refusal
        if self._path() != _API:
            return _Refusal(HTTPStatus.NOT_FOUND, "There is no such address.")
        # A page from a different site can send a form, but a browser never lets it send JSON.
        if self.headers.get_content_type() != _JSON:
            return _Refusal(HTTPStatus.UNSUPPORTED_MEDIA_TYPE, "The request must be JSON.")
        length = self.headers.get("Content-Length", "")
        if not length.isdecimal():
            return _Refusal(HTTPStatus.LENGTH_REQUIRED, "The request has no length.")
        if int(length) > _MAX_REQUEST_BYTES:
            return _Refusal(HTTPStatus.CONTENT_TOO_LARGE, "The request is too large.")
        return _parse(self.rfile.read(int(length)))

    def _path(self) -> str:
        return self.path.partition("?")[0]

    def _wrong_host(self) -> _Refusal | None:
        if _THIS_COMPUTER.fullmatch(self.headers.get("Host", "")):
            return None
        return _Refusal(HTTPStatus.FORBIDDEN, "Open the page with the address http://localhost.")

    def _other_page(self) -> _Refusal | None:
        """Refuse a request of a web page that does not come from this server."""
        origin = self.headers.get("Origin")
        if origin is None or origin == f"http://{self.headers['Host']}":
            return None
        return _Refusal(HTTPStatus.FORBIDDEN, "The request comes from a different web site.")

    def _refuse(self, refusal: _Refusal) -> None:
        self._send(refusal.status, "text/plain", refusal.reason.encode())

    def _send(self, status: HTTPStatus, content_type: str, content: bytes) -> None:
        self.send_response(status)
        self.send_header("Content-Type", content_type)
        self.send_header("Content-Length", str(len(content)))
        self.send_header("X-Content-Type-Options", "nosniff")
        # No other site can show the page inside its own page, and take the clicks of the user.
        self.send_header("Content-Security-Policy", "frame-ancestors 'none'")
        self.end_headers()
        self.wfile.write(content)

    @override
    def log_request(self, code: int | str = "-", size: int | str = "-") -> None:
        """Write nothing. A correct request is not interesting."""


def _files(folder: Path) -> Mapping[str, bytes]:
    """Read the web page. The server can then never send a different file of the computer."""
    files = {
        f"/{path.relative_to(folder).as_posix()}": path.read_bytes()
        for path in folder.rglob("*")
        if path.is_file()
    }
    return {**files, "/": files["/index.html"]}


class EditorServer(ThreadingHTTPServer):
    """The web server of the editor."""

    daemon_threads = True
    # A browser opens some connections at the same time. The standard value of 5 can be too small.
    request_queue_size = 64

    def __init__(self, root: Path, page: Path, address: tuple[str, int]) -> None:
        """Use the folder of the repository, the folder of the web page, and an address."""
        self.api = GraphQLApi(FactoryEditor(root), root / "api")
        self.files = _files(page)
        super().__init__(address, _Handler)
