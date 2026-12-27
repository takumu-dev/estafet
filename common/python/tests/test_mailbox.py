import asyncio
import logging

import pytest
from estafet_common.mailbox import Mailbox


async def test_the_mailbox_waits_for_all_messages() -> None:
    mailbox = Mailbox()
    waiting = asyncio.create_task(mailbox.wait_until_received({"a": 2, "b": 1}))
    for program in ("a", "b"):
        mailbox.count_received(program)
        await asyncio.sleep(0)
        assert not waiting.done()

    mailbox.count_received("a")

    async with asyncio.timeout(1):
        await waiting


async def test_a_lost_message_stops_the_program_only_one_time(
    caplog: pytest.LogCaptureFixture,
) -> None:
    mailbox = Mailbox(lost_seconds=0.01)
    with caplog.at_level(logging.WARNING):
        await mailbox.wait_until_received({"a": 3})
        await mailbox.wait_until_received({"a": 3})

    assert caplog.messages == ["3 messages of a did not come."]


async def test_the_sent_messages_have_a_number_for_each_program() -> None:
    mailbox = Mailbox()
    for program in ("a", "b", "a"):
        mailbox.count_sent(program)

    assert mailbox.sent == {"a": 2, "b": 1}
