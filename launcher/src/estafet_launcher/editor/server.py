"""Gives the web page of the editor and its API to a browser on this computer."""

import json
import mimetypes
from collections.abc import Mapping
from dataclasses import dataclass
from http import HTTPStatus
from http.server import ThreadingHTTPServer
from pathlib import Path
from typing import Any, cast

from estafet_common.local_http import JSON_TYPE, HttpRefusal, LocalRequestHandler

from estafet_launcher.editor.factory_editor import LARGEST_NUMBER, FactoryEditor
from estafet_launcher.editor.graphql_api import GraphQLApi

_API = "/graphql"


@dataclass(frozen=True, slots=True)
class _Request:
    """The GraphQL operation in a request."""

    query: str
    variables: dict[str, Any] | None


def _whole_number(text: str) -> int | float:
    """Read a whole number of a browser, which writes a large number in the same form."""
    number = int(text)
    return number if abs(number) <= LARGEST_NUMBER else float(text)


class _Handler(LocalRequestHandler):
    """Answers one request."""

    server: EditorServer

    def do_GET(self) -> None:
        """Send a file of the web page."""
        if refusal := self.wrong_host():
            self._refuse(refusal)
            return
        path = self.address()
        file = self.server.files.get(path)
        if file is None:
            self._refuse(HttpRefusal(HTTPStatus.NOT_FOUND, "There is no such file."))
            return
        self.send_content(HTTPStatus.OK, mimetypes.guess_type(path)[0] or "text/html", file)

    def do_POST(self) -> None:
        """Do an operation of the API."""
        request = self._read_request()
        if isinstance(request, HttpRefusal):
            self._refuse(request)
            return
        answer = self.server.api.answer(request.query, request.variables)
        self.send_content(HTTPStatus.OK, JSON_TYPE, json.dumps(answer).encode())

    def _read_request(self) -> _Request | HttpRefusal:
        if refusal := self.wrong_host() or self.other_page():
            return refusal
        if self.address() != _API:
            return HttpRefusal(HTTPStatus.NOT_FOUND, "There is no such address.")
        match self.read_json(_whole_number):
            case HttpRefusal() as refusal:
                return refusal
            case {"query": str(query), "variables": dict(variables)}:
                return _Request(query, cast("dict[str, Any]", variables))
            case {"query": str(query)}:
                return _Request(query, None)
            case _:
                return HttpRefusal(HTTPStatus.BAD_REQUEST, "The request has no GraphQL query.")

    def _refuse(self, refusal: HttpRefusal) -> None:
        self.send_content(refusal.status, "text/plain", refusal.reason.encode())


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
