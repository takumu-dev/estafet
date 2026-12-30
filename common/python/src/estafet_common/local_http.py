"""What each web server for the browser of this computer needs. It refuses all other web sites."""

import json
import re
from collections.abc import Callable
from dataclasses import dataclass
from http import HTTPStatus
from http.server import BaseHTTPRequestHandler
from typing import override

JSON_TYPE = "application/json"
# The name of a web site can also point to this computer, and that site must not get data.
_THIS_COMPUTER = re.compile(r"(localhost|127\.0\.0\.1|\[::1\])(:\d+)?")
_MAX_REQUEST_BYTES = 1_000_000
_TIMEOUT_SECONDS = 30


@dataclass(frozen=True, slots=True)
class HttpRefusal:
    """Why the server does not answer a request."""

    status: HTTPStatus
    reason: str


class LocalRequestHandler(BaseHTTPRequestHandler):
    """Checks one request, and writes its answer. A subclass has the addresses."""

    timeout = _TIMEOUT_SECONDS

    def address(self) -> str:
        """Return the path of the request without its query."""
        return self.path.partition("?")[0]

    def wrong_host(self) -> HttpRefusal | None:
        """Refuse a host name that is not a name of this computer."""
        if _THIS_COMPUTER.fullmatch(self.headers.get("Host", "")):
            return None
        return HttpRefusal(HTTPStatus.FORBIDDEN, "Open the page with the address http://localhost.")

    def other_page(self) -> HttpRefusal | None:
        """Refuse a request of a web page that does not come from this server."""
        origin = self.headers.get("Origin")
        if origin is None or origin == f"http://{self.headers['Host']}":
            return None
        return HttpRefusal(HTTPStatus.FORBIDDEN, "The request comes from a different web site.")

    def read_json(self, parse_int: Callable[[str], int | float] = int) -> object | HttpRefusal:
        """Return the content of a request, or why it is not JSON."""
        # A page from a different site can send a form, but a browser never lets it send JSON.
        if self.headers.get_content_type() != JSON_TYPE:
            return HttpRefusal(HTTPStatus.UNSUPPORTED_MEDIA_TYPE, "The request must be JSON.")
        length = self.headers.get("Content-Length", "")
        if not length.isdecimal():
            return HttpRefusal(HTTPStatus.LENGTH_REQUIRED, "The request has no length.")
        if int(length) > _MAX_REQUEST_BYTES:
            return HttpRefusal(HTTPStatus.CONTENT_TOO_LARGE, "The request is too large.")
        try:
            content: object = json.loads(self.rfile.read(int(length)), parse_int=parse_int)
        except ValueError, RecursionError:
            return HttpRefusal(HTTPStatus.BAD_REQUEST, "The request is not JSON.")
        return content

    def send_content(self, status: HTTPStatus, content_type: str, content: bytes) -> None:
        """Write the full answer."""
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
