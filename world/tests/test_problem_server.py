"""The web interface for the problems, on a real connection. It obeys api/problems/openapi.yaml."""

import http.client
import json
from collections.abc import Iterator
from pathlib import Path

import pytest
import yaml
from estafet_world.delays import DelayKind, Delays
from estafet_world.problem_server import ProblemServer
from jsonschema import Draft202012Validator

JSON = {"Content-Type": "application/json"}
DEFINITION = yaml.safe_load(
    Path(__file__).parents[2].joinpath("api/problems/openapi.yaml").read_text(encoding="utf-8")
)


def check_answer(method: str, status: int, content: object) -> None:
    """Check that the definition has this answer."""
    answer = DEFINITION["paths"]["/problems"][method.lower()]["responses"][str(status)]
    if "$ref" in answer:
        answer = DEFINITION["components"]["responses"][answer["$ref"].rpartition("/")[2]]
    schema = answer["content"]["application/json"]["schema"]
    Draft202012Validator(schema | {"components": DEFINITION["components"]}).validate(content)


class Page:
    """The web page of the run, and the clock of the run."""

    def __init__(self) -> None:
        self.now = 12.5
        self.delays = Delays({"cnc-1": DelayKind("slow", 180.0)}, lambda: self.now)
        self.port = 0

    def send(
        self, method: str, body: str | None = None, path: str = "/problems", **headers: str
    ) -> tuple[int, dict[str, object]]:
        connection = http.client.HTTPConnection("127.0.0.1", self.port, timeout=10)
        names = {name.replace("_", "-"): text for name, text in headers.items()}
        connection.request(method, path, body, JSON | names)
        answer = connection.getresponse()
        content = json.loads(answer.read())
        connection.close()
        if path == "/problems":
            check_answer(method, answer.status, content)
        return answer.status, content


@pytest.fixture
def page() -> Iterator[Page]:
    page = Page()
    server = ProblemServer(page.delays, ("127.0.0.1", 0))
    page.port = server.server_address[1]
    with server.serving():
        yield page


def test_the_page_makes_a_problem_and_reads_it_again(page: Page) -> None:
    waiting = {
        "number": 1,
        "device": "cnc-1",
        "kind": "slow",
        "seconds": 180.0,
        "reportedAt": 12.5,
        "startedAt": None,
        "state": "waiting",
    }
    assert page.send("POST", '{"device": "cnc-1"}') == (201, waiting)

    page.now = 20.0
    page.delays.start_or_continue("cnc-1")

    assert page.send("GET") == (
        200,
        {
            "possible": [{"device": "cnc-1", "kind": "slow", "seconds": 180.0}],
            "problems": [waiting | {"startedAt": 20.0, "state": "active"}],
        },
    )


@pytest.mark.parametrize(
    ("body", "status"),
    [
        ('{"device": "moon"}', 404),
        ('{"device": 1}', 400),
        ('{"device": "cnc-1", "seconds": 9}', 400),
        ("[]", 400),
        ("{", 400),
        ("[" * 100_000, 400),
    ],
)
def test_a_wrong_request_makes_no_problem(page: Page, body: str, status: int) -> None:
    code, content = page.send("POST", body)

    assert code == status
    assert content["message"]
    assert page.delays.all() == ()


def test_a_device_with_a_problem_gets_no_second_one(page: Page) -> None:
    page.send("POST", '{"device": "cnc-1"}')

    assert page.send("POST", '{"device": "cnc-1"}') == (
        409,
        {"message": "The device cnc-1 has a problem now."},
    )


@pytest.mark.parametrize(
    "headers",
    [
        {"Origin": "http://evil.example"},
        {"Origin": "null"},
        {"Host": "evil.example"},
        {"Content_Type": "text/plain"},
    ],
)
def test_a_different_web_site_makes_no_problem(page: Page, headers: dict[str, str]) -> None:
    assert page.send("POST", '{"device": "cnc-1"}', **headers)[0] in {403, 415}
    assert page.delays.all() == ()


def test_a_different_web_site_reads_no_problems(page: Page) -> None:
    assert page.send("GET", Host="evil.example")[0] == 403


def test_there_is_only_one_address(page: Page) -> None:
    assert page.send("GET", path="/")[0] == 404
