"""The visual editor changes factory files through a GraphQL API."""

import heapq
import http.client
import json
import shutil
import threading
import time
from collections.abc import Iterator
from contextlib import closing, contextmanager
from pathlib import Path
from typing import Any

import pytest
import yaml
from estafet_launcher.__main__ import main
from estafet_launcher.editor.server import EditorServer

ROOT = Path(__file__).parents[2]
# The time of the fixed calculation on a laptop without other work. The time limits are for
# this laptop, and the calculation compares each other computer with it.
_REFERENCE_SECONDS = 0.036


@pytest.fixture
def root(tmp_path: Path) -> Path:
    for folder in ("api", "factories", "products", "scenarios"):
        shutil.copytree(ROOT / folder, tmp_path / folder)
    page = tmp_path / "page"
    (page / "assets").mkdir(parents=True)
    (page / "index.html").write_text("<title>The page</title>", encoding="utf-8")
    (page / "assets/main.js").write_text("run();", encoding="utf-8")
    return tmp_path


class Page:
    """Speaks to the editor as the web page does."""

    def __init__(self, port: int) -> None:
        self.port = port

    def send(
        self, method: str, path: str, body: str | None = None, **headers: str
    ) -> tuple[int, str, str]:
        """Return the status, the content type and the text of the answer."""
        names = {name.replace("_", "-"): value for name, value in headers.items()}
        # The limit only ends a wait without an end, so it is long enough for a busy computer.
        connection = http.client.HTTPConnection("127.0.0.1", self.port, timeout=120)
        # An open connection would be an error in one of the next tests.
        with closing(connection):
            connection.request(method, path, body, names)
            response = connection.getresponse()
            text = response.read().decode()
            return response.status, response.headers.get("Content-Type", ""), text

    def ask(self, query: str, **variables: object) -> dict[str, Any]:
        body = json.dumps({"query": query, "variables": variables})
        status, _, text = self.send("POST", "/graphql", body, Content_Type="application/json")
        answer = json.loads(text)
        assert (status, answer.get("errors")) == (200, None)
        data: dict[str, Any] = answer["data"]
        return data

    def open(self, name: str) -> dict[str, Any]:
        query = "query ($name: String!) { factory(name: $name) { content } }"
        content: dict[str, Any] = self.ask(query, name=name)["factory"]["content"]
        return content

    def check(self, factory: object) -> dict[str, Any]:
        query = """query ($factory: FactoryContent!) { checkFactory(factory: $factory) {
          errors { text paths } hints scenarios { name problems }
          objects { path outlines { x y } entrance { x y } places { name x y } reach }
        } }"""
        check: dict[str, Any] = self.ask(query, factory=factory)["checkFactory"]
        return check

    def errors(self, factory: object) -> list[tuple[str, list[str]]]:
        return [(error["text"], error["paths"]) for error in self.check(factory)["errors"]]

    def revision(self, name: str) -> str:
        query = "query ($name: String!) { factory(name: $name) { revision } }"
        revision: str = self.ask(query, name=name)["factory"]["revision"]
        return revision

    def save(
        self, name: str, factory: object, revision: str | None = None
    ) -> tuple[bool, list[str]]:
        """Save a new factory, or a changed one with the revision of its file."""
        query = """mutation ($name: String!, $factory: FactoryContent!, $revision: String) {
          saveFactory(name: $name, factory: $factory, revision: $revision) {
            revision errors { text }
          }
        }"""
        result = self.ask(query, name=name, factory=factory, revision=revision)["saveFactory"]
        errors = [error["text"] for error in result["errors"]]
        is_saved = result["revision"] is not None
        assert not is_saved or result["revision"] == self.revision(name)
        return is_saved, errors


@pytest.fixture
def page(root: Path) -> Iterator[Page]:
    with EditorServer(root, root / "page", ("127.0.0.1", 0)) as server:
        thread = threading.Thread(target=server.serve_forever)
        thread.start()
        yield Page(server.server_address[1])
        server.shutdown()
        thread.join()


def _device(factory: dict[str, Any], area: str, name: str) -> dict[str, Any]:
    [device] = [machine for machine in _machines(factory, area) if machine["name"] == name]
    return device


def _machines(factory: dict[str, Any], area: str = "machining") -> list[dict[str, Any]]:
    machines: list[dict[str, Any]] = factory["areas"][area]["machines"]
    return machines


def test_the_small_factory_is_read_only_and_has_no_errors(page: Page) -> None:
    assert page.ask("{ factories { name isReadOnly } }") == {
        "factories": [{"name": "small", "isReadOnly": True}]
    }

    check = page.check(page.open("small"))

    assert check["errors"] == []
    assert {scenario["name"] for scenario in check["scenarios"]} == {
        path.stem for path in (ROOT / "scenarios").glob("*.yaml")
    }
    assert [scenario for scenario in check["scenarios"] if scenario["problems"]] == []


def test_an_error_is_at_each_object_that_has_it(page: Page) -> None:
    factory = page.open("small")
    _device(factory, "machining", "cnc-1")["position"] = [0.7, 4.0]
    _device(factory, "inspection", "inspection-1")["position"] = [6.0, 0.0]

    assert page.errors(factory) == [
        (
            "The objects cnc-1 and wash-1 touch each other.",
            ["$.areas.machining.machines[0]", "$.areas.machining.machines[1]"],
        ),
        (
            "The place inspection-1 is out of the reach of arm-2.",
            ["$.areas.inspection.machines[0]"],
        ),
    ]


def test_an_error_of_a_part_of_an_object_is_at_the_object(page: Page) -> None:
    factory = page.open("small")
    factory["areas"]["inspection"]["storage"]["position"] = [3.0, 0.0]
    factory["areas"]["machining"]["docks"][1]["position"] = [0.35, 2.0]
    factory["areas"]["bay"]["places"][0]["position"] = [-0.08, -2.0]

    paths = {path for _, paths in page.errors(factory) for path in paths}

    assert paths == {
        "$.areas.inspection.storage",
        "$.areas.machining.docks[1]",
        "$.areas.bay.places[0]",
    }


def test_a_name_that_two_objects_have_is_an_error_at_both(page: Page) -> None:
    factory = page.open("small")
    factory["areas"]["bay"]["arm"]["name"] = "vehicle-2"
    factory["fleet_manager"]["name"] = "world"

    assert page.errors(factory) == [
        ("The name vehicle-2 is not unique.", ["$.areas.bay.arm", "$.vehicles[1]"]),
        ("The name world is reserved.", ["$.fleet_manager"]),
    ]


def test_two_devices_with_one_address_are_an_error(page: Page) -> None:
    factory = page.open("small")
    _machines(factory).append(
        _device(factory, "machining", "wash-1") | {"name": "wash-2", "position": [0.7, 6.0]}
    )

    errors = page.errors(factory)

    assert errors[0] == (
        "The devices wash-1 and wash-2 have the same address tcp://wash-1:502.",
        ["$.areas.machining.machines[1]", "$.areas.machining.machines[2]"],
    )


def test_two_devices_can_have_one_address_with_different_settings(page: Page) -> None:
    factory = page.open("small")
    second = _device(factory, "machining", "wash-1") | {"name": "wash-2", "settings": {"unit": 2}}
    _machines(factory).append(second | {"position": [0.7, 6.0]})

    assert not any("address" in text for text, _ in page.errors(factory))


def test_a_storage_rack_without_its_planned_time_is_an_error(page: Page) -> None:
    factory = page.open("small")
    del factory["planned_times"]["storage_move"]

    assert page.errors(factory) == [
        (
            "The factory has a storage rack, but no planned time for storage_move.",
            ["$.areas.inspection.storage"],
        )
    ]


def test_an_error_of_the_fleet_is_at_its_area(page: Page) -> None:
    factory = page.open("small")
    factory["areas"]["machining"]["docks"].pop()

    [(text, paths)] = page.errors(factory)

    assert "machining" in text
    assert paths == ["$.areas.machining"]


@pytest.mark.parametrize("value", [51, -50.1, "left"])
def test_a_wrong_value_is_an_error_with_its_position(page: Page, value: object) -> None:
    factory = page.open("small")
    factory["areas"]["hall-2"] = factory["areas"].pop("machining")
    _device(factory, "hall-2", "wash-1")["position"][0] = value

    check = page.check(factory)

    assert [error["paths"] for error in check["errors"]] == [
        ["$.areas.hall-2.machines[1].position[0]"]
    ]
    assert (check["objects"], check["scenarios"]) == ([], [])


@pytest.mark.parametrize("content", [7, "text", [], {}, {"version": 1, "x": {"y": None}}])
def test_contents_that_are_no_factory_are_an_error(page: Page, content: object) -> None:
    assert page.errors(content)


def test_contents_with_too_many_levels_are_an_error(page: Page) -> None:
    content: object = {}
    for _ in range(900):
        content = {"settings": content}
    assert page.errors(content)


def test_a_scenario_that_the_factory_cannot_do_is_no_error(page: Page) -> None:
    factory = page.open("small")
    _device(factory, "machining", "wash-1")["accepts"] = {"shapes": ["tube"]}

    check = page.check(factory)

    problems = {scenario["name"]: scenario["problems"] for scenario in check["scenarios"]}
    assert check["errors"] == []
    assert problems["one-part"] == []
    assert any("does not accept the shape" in problem for problem in problems["full-run"])


def test_a_scenario_with_an_error_shows_the_reason(root: Path, page: Page) -> None:
    path = root / "scenarios/one-part.yaml"
    problem = "problems:\n  - { part: feet-9, step: 1, extra_seconds: 5 }\n"
    path.write_text(path.read_text(encoding="utf-8") + problem, encoding="utf-8")

    check = page.check(page.open("small"))

    problems = {scenario["name"]: scenario["problems"] for scenario in check["scenarios"]}
    assert problems["one-part"] == [
        "The run has no part feet-9, but the scenario has a problem for it."
    ]


def test_a_factory_with_a_wrong_products_file_has_an_error(root: Path, page: Page) -> None:
    path = root / "products/toy-robot.yaml"
    path.write_text(path.read_text(encoding="utf-8").replace("from: plate", "from: wood"), "utf-8")
    factory = page.open("small")

    check = page.check(factory)

    problem = "toy-robot.yaml, $.parts.feet.from: There is no material wood."
    assert check["errors"] == [{"text": problem, "paths": ["$.products"]}]
    assert {tuple(scenario["problems"]) for scenario in check["scenarios"]} == {(problem,)}
    assert page.save("mine", factory) == (False, [problem])


def test_a_factory_does_not_need_a_products_file(page: Page) -> None:
    factory = page.open("small")
    del factory["products"]

    check = page.check(factory)

    problems = {scenario["name"]: scenario["problems"] for scenario in check["scenarios"]}
    assert check["errors"] == []
    assert problems["one-part"] == []
    assert problems["full-run"] == [
        "full-run.yaml must have the field products, because the factory file does not have it."
    ]


def test_the_shape_of_an_object_does_not_depend_on_its_turn(page: Page) -> None:
    factory = page.open("small")
    before = page.check(factory)["objects"]
    for area in factory["areas"].values():
        for entry in [*area.get("machines", []), *area["docks"], *area.get("places", [])]:
            entry["turn"] = 33

    assert page.check(factory)["objects"] == before


def test_the_floor_plan_has_the_shape_of_each_object(page: Page) -> None:
    objects = {item["path"]: item for item in page.check(page.open("small"))["objects"]}

    arm = objects["$.areas.machining.arm"]
    assert arm["reach"] == pytest.approx(0.745, abs=0.001)
    assert (arm["places"], arm["entrance"]) == ([], [])

    cnc = objects["$.areas.machining.machines[0]"]
    assert cnc["reach"] is None
    assert cnc["places"] == [{"name": "cnc-1", "x": 0, "y": 0}]
    [outline] = cnc["outlines"]
    # The part stands in the machine, and the front side of the machine is at the smaller y.
    assert min(corner["y"] for corner in outline) < 0 < max(corner["y"] for corner in outline)

    row = objects["$.areas.machining.places[0]"]
    assert [place["x"] for place in row["places"]] == pytest.approx(
        [-0.375, -0.225, -0.075, 0.075, 0.225, 0.375]
    )

    dock = objects["$.areas.machining.docks[0]"]
    assert dock["outlines"]
    assert len(dock["entrance"]) == 4

    # The rack, its robot and the table have one outline each.
    assert len(objects["$.areas.inspection.storage"]["outlines"]) > 1
    assert objects["$.vehicles[1]"]["outlines"] == []


def test_a_wrong_factory_also_has_a_floor_plan(page: Page) -> None:
    factory = page.open("small")
    _device(factory, "machining", "cnc-1")["position"] = [0.0, 4.0]

    check = page.check(factory)

    assert check["errors"]
    assert len(check["objects"]) == len(page.check(page.open("small"))["objects"])


def _products(page: Page) -> list[dict[str, Any]]:
    query = "{ products { kind vendor model plugin type address } }"
    products: list[dict[str, Any]] = page.ask(query)["products"]
    return products


def _devices(factory: dict[str, Any]) -> Iterator[tuple[str, dict[str, Any]]]:
    for area in factory["areas"].values():
        yield "ARM", area["arm"]
        for machine in area.get("machines", []):
            yield "MACHINE", machine
        if "storage" in area:
            yield "STORAGE_ROBOT", area["storage"]["robot"]
    yield "FLEET_MANAGER", factory["fleet_manager"]
    for vehicle in factory["vehicles"]:
        yield "VEHICLE", vehicle


def test_the_products_have_all_that_a_device_in_the_factory_needs(page: Page) -> None:
    products = {(item["kind"], item["vendor"], item["model"]): item for item in _products(page)}
    used = set()
    for kind, device in _devices(page.open("small")):
        key = (kind, device["vendor"], device["model"])
        used.add(key)
        product = products[key]
        assert product["plugin"] == device.get("plugin")
        assert product["type"] == device.get("type")
        address = product["address"]
        if address is not None:
            name = device["name"]
            address = address.format(name=name, ros_name=name.replace("-", "_"))
        assert address == device.get("address")
    assert set(products) == used


def _install(root: Path, plugin: str, devices: list[dict[str, str]]) -> None:
    folder = root / "plugins" / plugin
    folder.mkdir(parents=True)
    (folder / "simulated-devices.yaml").write_text(
        yaml.safe_dump({"devices": devices}), encoding="utf-8"
    )


def test_the_products_of_an_installed_plugin_are_there(root: Path, page: Page) -> None:
    eye = {"kind": "machine", "vendor": "Acme", "model": "Eye 1", "image": "acme-eye:1.0"}
    complete = eye | {"type": "inspection", "address": "http://{name}:9000"}
    _install(root, "acme", [complete, eye | {"model": "Eye 2"}])
    # A plugin with an error must not stop the editor.
    _install(root, "broken", [{"kind": "table"}])

    own = [product for product in _products(page) if product["vendor"] == "Acme"]

    assert own == [
        {
            "kind": "MACHINE",
            "vendor": "Acme",
            "model": "Eye 1",
            "plugin": "acme",
            "type": "inspection",
            "address": "http://{name}:9000",
        }
    ]


def test_an_error_of_a_plugin_in_the_factory_blocks_the_save(root: Path, page: Page) -> None:
    _install(root, "broken", [{"kind": "table"}])
    factory = page.open("small")
    _device(factory, "machining", "wash-1")["plugin"] = "broken"

    is_saved, errors = page.save("mine", factory)

    assert not is_saved
    assert any("The plugin broken" in error for error in errors)
    paths = {
        path
        for text, paths in page.errors(factory)
        if "The plugin broken" in text
        for path in paths
    }
    assert paths == {"$.areas.machining.machines[1]"}


def test_a_saved_factory_has_all_fields_and_starts(root: Path, page: Page) -> None:
    factory = page.open("small")
    factory["longest_delay"] = 700
    _device(factory, "machining", "cnc-1")["settings"] = {"note": "für später: yes", "level": 1.5}
    _device(factory, "machining", "cnc-1")["position"] = [-0.65, 4.0]

    assert page.save("my-factory-2", factory) == (True, [])

    assert page.open("my-factory-2") == factory | {"name": "my-factory-2"}
    assert page.ask("{ factories { name isReadOnly } }")["factories"] == [
        {"name": "my-factory-2", "isReadOnly": False},
        {"name": "small", "isReadOnly": True},
    ]
    arguments = ["full-run", f"--root={root}", f"--output={root}/run", "--run=r", "--version=0"]
    assert main([*arguments, "--factory=my-factory-2"]) == 0


def test_a_factory_with_an_error_is_not_saved(root: Path, page: Page) -> None:
    factory = page.open("small")
    assert page.save("mine", factory) == (True, [])
    before = (root / "factories/mine.yaml").read_bytes()
    _machines(factory)[0]["position"] = [0.0, 4.0]

    is_saved, errors = page.save("mine", factory, page.revision("mine"))

    assert not is_saved
    assert "The objects arm-1 and cnc-1 touch each other." in errors
    assert (root / "factories/mine.yaml").read_bytes() == before


def test_a_new_factory_never_replaces_another_one(root: Path, page: Page) -> None:
    factory = page.open("small")
    assert page.save("mine", factory) == (True, [])
    factory["longest_delay"] = 700

    assert page.save("mine", factory) == (
        False,
        ["There is already a factory with the name mine."],
    )
    assert page.open("mine")["longest_delay"] == 600

    assert page.save("mine", factory, page.revision("mine")) == (True, [])
    assert page.open("mine")["longest_delay"] == 700
    assert {path.name for path in (root / "factories").iterdir()} == {"mine.yaml", "small.yaml"}


def test_a_save_never_replaces_the_changes_of_a_different_program(root: Path, page: Page) -> None:
    factory = page.open("small")
    assert page.save("mine", factory) == (True, [])
    old = page.revision("mine")
    path = root / "factories/mine.yaml"
    path.write_text(path.read_text().replace("longest_delay: 600", "longest_delay: 900"))
    changed = (
        "The file mine.yaml is not the one that you opened, because a different program or page "
        "changed or removed it. Make a copy to keep your changes."
    )

    assert page.save("mine", factory, old) == (False, [changed])
    assert page.open("mine")["longest_delay"] == 900

    path.unlink()
    assert page.save("mine", factory, old) == (False, [changed])
    assert not path.exists()


def test_a_repeated_save_is_correct(page: Page) -> None:
    factory = page.open("small")
    assert page.save("mine", factory) == (True, [])
    # The page did not get the answer, so it saves the same factory again.
    assert page.save("mine", factory) == (True, [])
    old = page.revision("mine")
    factory["longest_delay"] = 700
    assert page.save("mine", factory, old) == (True, [])
    assert page.save("mine", factory, old) == (True, [])


def _large_factory(page: Page) -> dict[str, Any]:
    factory = page.open("small")
    for name, (x, y) in {"inspection": (30, 30), "machining": (-34, 26), "bay": (32, -31)}.items():
        area = factory["areas"][name]
        entries = [area["arm"], *area.get("machines", []), *area["places"], *area["docks"]]
        for entry in [*entries, *([area["storage"]] if "storage" in area else [])]:
            entry["position"] = [entry["position"][0] + x, entry["position"][1] + y]

    return factory


def _reference_seconds() -> float:
    """Measure a fixed calculation that works in the same way as the search for a road."""
    start = time.process_time()
    size = 200
    distances = {(0, 0): 0}
    waiting = [(0, (0, 0))]
    while waiting:
        distance, (x, y) = heapq.heappop(waiting)
        for cell in ((x + 1, y), (x - 1, y), (x, y + 1), (x, y - 1)):
            if min(cell) >= 0 and max(cell) < size and cell not in distances:
                distances[cell] = distance + 1
                heapq.heappush(waiting, (distance + 1, cell))
    return time.process_time() - start


@contextmanager
def _short_work(limit_seconds: float) -> Iterator[None]:
    """Fail if the work needs too much time of the processor.

    The page waits 30 seconds for an answer, so each limit is much shorter. It is the time on a
    computer without other work. Other programs make the processor slower, and the same work then
    needs up to five times more. A fixed calculation before and after the work measures this.
    """
    before = _reference_seconds()
    start = time.process_time()
    yield
    seconds = time.process_time() - start
    slowness = (before + _reference_seconds()) / 2 / _REFERENCE_SECONDS
    assert seconds / slowness < limit_seconds, f"{seconds=:.2f}, {slowness=:.2f}"


def test_a_large_factory_does_not_need_a_long_time(page: Page) -> None:
    factory = _large_factory(page)

    with _short_work(limit_seconds=5):
        assert page.errors(factory) == []


def test_a_closed_area_in_a_large_factory_does_not_need_a_long_time(page: Page) -> None:
    factory = _large_factory(page)
    bay = factory["areas"]["bay"]
    x, y = bay["arm"]["position"]
    walls: list[tuple[float, float, int]] = [
        (-3, -1.5, 90),
        (-3, 1.5, 90),
        (3, -1.5, 90),
        (3, 1.5, 90),
    ]
    walls += [(-1.5, -3, 0), (1.5, -3, 0), (-1.5, 3, 0), (1.5, 3, 0)]
    bay["places"] += [
        {"name": f"wall-{number}", "type": "waiting", "count": 20}
        | {"position": [x + right, y + up], "turn": turn}
        for number, (right, up, turn) in enumerate(walls)
    ]

    with _short_work(limit_seconds=10):
        errors = page.errors(factory)

    no_way = {text for text, _ in errors if text.startswith("No vehicle can drive")}
    # In each direction, two docks of the bay have no way to the four docks of the other areas.
    assert len(no_way) == 16


def test_a_large_number_of_a_browser_does_not_stop_the_editor(page: Page) -> None:
    factory = page.open("small")
    _device(factory, "machining", "cnc-1")["accepts"] = {"max_mass": 10**20}

    assert page.save("mine", factory) == (True, [])

    device = _device(page.open("mine"), "machining", "cnc-1")
    assert device["accepts"] == {"max_mass": 1e20}


def test_a_saved_file_is_easy_to_read(root: Path, page: Page) -> None:
    assert page.save("mine", page.open("small")) == (True, [])

    path = root / "factories/mine.yaml"
    lines = path.read_text(encoding="utf-8").splitlines()
    # The fields have the sequence of the small factory, and a position is on one line.
    assert lines[1:3] == ["version: 1", "name: mine"]
    assert "position: [0, 4]" in {line.strip() for line in lines}
    # All programs of a run can read it.
    assert path.stat().st_mode & 0o777 == 0o644


def test_a_number_that_a_browser_would_change_is_a_problem(root: Path, page: Page) -> None:
    factory = page.open("small")
    _device(factory, "machining", "cnc-1")["settings"] = {"serial": [2**53]}
    text = yaml.safe_dump(factory | {"name": "mine"})
    (root / "factories/mine.yaml").write_text(text, encoding="utf-8")

    answer = page.ask('{ factory(name: "mine") { content problems } }')["factory"]

    problem = (
        "mine.yaml has the number 9007199254740992. It is too large for the web page. Use a text "
        "editor for this file."
    )
    assert answer == {
        "content": None,
        "problems": [problem],
    }


@pytest.mark.parametrize(
    "name",
    [
        "",
        "small",
        "../scenarios/one-part",
        "/factory",
        "a/b",
        "a.b",
        "..",
        "Mine",
        "1st",
        "mine\n",
        "mine\0",
        "a" * 41,
    ],
)
def test_a_wrong_name_changes_no_file(root: Path, page: Page, name: str) -> None:
    before = {path: path.read_bytes() for path in root.rglob("*") if path.is_file()}

    is_saved, [error] = page.save(name, page.open("small"))

    assert (is_saved, error.endswith(".")) == (False, True)
    assert {path: path.read_bytes() for path in root.rglob("*") if path.is_file()} == before


@pytest.mark.parametrize("name", ["missing", "../factories/small", "small.yaml", ""])
def test_no_name_opens_a_different_file(page: Page, name: str) -> None:
    assert page.ask("query ($name: String!) { factory(name: $name) { name } }", name=name) == {
        "factory": None
    }


def test_a_factory_file_with_an_error_shows_the_reason(root: Path, page: Page) -> None:
    (root / "factories/mine.yaml").write_text("version: 2", encoding="utf-8")

    answer = page.ask('{ factory(name: "mine") { content problems } }')["factory"]

    assert answer["content"] is None
    assert any(problem.startswith("mine.yaml, $") for problem in answer["problems"])


def test_a_folder_without_write_permission_gives_a_reason(root: Path, page: Page) -> None:
    folder = root / "factories"
    folder.chmod(0o555)
    try:
        is_saved, errors = page.save("mine", page.open("small"))
    finally:
        folder.chmod(0o755)
    assert (is_saved, errors) == (
        False,
        ["The file mine.yaml cannot be written: Permission denied."],
    )


SAVE = json.dumps(
    {"query": 'mutation { saveFactory(name: "bad", factory: {}) { revision } }', "variables": None}
)


@pytest.mark.parametrize(
    ("headers", "status"),
    [
        ({"Content_Type": "application/json"}, 200),
        ({"Content_Type": "application/json", "Origin": "http://127.0.0.1:{port}"}, 200),
        ({"Content_Type": "application/json", "Host": "localhost:9999"}, 200),
        ({"Content_Type": "text/plain"}, 415),
        ({"Content_Type": "application/x-www-form-urlencoded"}, 415),
        ({}, 415),
        ({"Content_Type": "application/json", "Origin": "http://evil.example"}, 403),
        ({"Content_Type": "application/json", "Origin": "http://127.0.0.1:1"}, 403),
        ({"Content_Type": "application/json", "Origin": "null"}, 403),
        ({"Content_Type": "application/json", "Host": "evil.example"}, 403),
        ({"Content_Type": "application/json", "Host": "localhost.evil.example"}, 403),
        ({"Content_Type": "application/json", "Host": "[broken"}, 403),
    ],
)
def test_a_different_web_site_cannot_use_the_api(
    page: Page, headers: dict[str, str], status: int
) -> None:
    own = {name: value.replace("{port}", str(page.port)) for name, value in headers.items()}
    assert page.send("POST", "/graphql", SAVE, **own)[0] == status


@pytest.mark.parametrize(
    ("body", "status"),
    [("{", 400), ("[]", 400), ("{}", 400), ('{"query": 1}', 400), ("[" * 100_000, 400)],
)
def test_a_wrong_request_gets_an_answer(page: Page, body: str, status: int) -> None:
    assert page.send("POST", "/graphql", body, Content_Type="application/json")[0] == status


def test_a_very_large_request_is_refused_before_it_is_read(page: Page) -> None:
    headers = {"Content_Type": "application/json", "Content_Length": "1000000000"}
    assert page.send("POST", "/graphql", "", **headers)[0] == 413
    headers["Content_Length"] = "-1"
    assert page.send("POST", "/graphql", "", **headers)[0] == 411


def test_the_server_gives_the_page_and_no_other_file(page: Page) -> None:
    status, kind, text = page.send("GET", "/")
    assert (status, kind.split(";")[0], text) == (200, "text/html", "<title>The page</title>")
    status, kind, text = page.send("GET", "/assets/main.js?x=1")
    assert (status, kind.split(";")[0], text) == (200, "text/javascript", "run();")
    for path in ("/../factories/small.yaml", "/factories/small.yaml", "/graphql"):
        assert page.send("GET", path)[0] == 404
    assert page.send("POST", "/", SAVE, Content_Type="application/json")[0] == 404
    assert page.send("GET", "/", Host="evil.example")[0] == 403


def test_no_other_site_can_show_the_page_in_a_frame(page: Page) -> None:
    connection = http.client.HTTPConnection("127.0.0.1", page.port, timeout=10)
    connection.request("GET", "/")
    policy = connection.getresponse().headers["Content-Security-Policy"]
    connection.close()
    assert "frame-ancestors 'none'" in policy


def test_a_factory_without_a_reject_place_gets_a_hint(page: Page) -> None:
    factory = page.open("small")
    assert page.check(factory)["hints"] == []

    for area in factory["areas"].values():
        area["places"] = [row for row in area.get("places", []) if row["type"] != "reject"]

    check = page.check(factory)
    assert check["errors"] == []
    assert check["hints"] == [
        "The factory has no reject place, so a run ends with an error when a part is rejected."
    ]
    assert page.save("no-reject", factory) == (True, [])


@pytest.mark.parametrize("plugin", ["nobody", "brontavel"])
def test_an_unknown_plugin_gives_a_hint(root: Path, page: Page, plugin: str) -> None:
    factory = page.open("small")
    _device(factory, "machining", "cnc-1")["plugin"] = plugin

    check = page.check(factory)
    hint = (
        f"cnc-1: The editor does not know the plugin {plugin} for a machine. If the scheduler does "
        "not have it, the run does not start."
    )
    assert (check["errors"], check["hints"]) == ([], [hint])

    (root / "plugins" / plugin).mkdir(parents=True)
    assert page.check(factory)["hints"] == []
