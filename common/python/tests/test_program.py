import json
import logging
import os
import signal

import pytest
from estafet_common.program import start_log, stop_event


def test_each_log_record_is_one_json_line_with_the_run_and_the_part(
    capsys: pytest.CaptureFixture[str],
) -> None:
    start_log("arm-2", "run-7")
    logging.getLogger("arm").info("The arm holds\nthe part.", extra={"part": "B1", "order": 3})

    lines = capsys.readouterr().err.splitlines()

    assert len(lines) == 1
    record = json.loads(lines[0])
    del record["time"]
    assert record == {
        "level": "info",
        "program": "arm-2",
        "run": "run-7",
        "part": "B1",
        "order": 3,
        "message": "The arm holds\nthe part.",
    }


def test_a_record_of_an_error_shows_where_the_error_is(capsys: pytest.CaptureFixture[str]) -> None:
    start_log("arm-2", "run-7")
    try:
        int("seven")
    except ValueError:
        logging.getLogger("arm").exception("The order failed.")

    record = json.loads(capsys.readouterr().err)

    assert "ValueError" in record["error"]


async def test_the_stop_signal_of_docker_sets_the_event() -> None:
    stop = stop_event()

    assert not stop.is_set()
    os.kill(os.getpid(), signal.SIGTERM)

    await stop.wait()
