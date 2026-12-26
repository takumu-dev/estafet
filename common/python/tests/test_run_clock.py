import asyncio

from estafet_common import RunClock


async def let_others_run() -> None:
    for _ in range(3):
        await asyncio.sleep(0)


async def test_a_waiter_continues_when_the_clock_reaches_its_time() -> None:
    clock = RunClock()
    waiter = asyncio.create_task(clock.wait_until(2.0))
    await let_others_run()

    clock.advance_to(1.9)
    await let_others_run()
    assert not waiter.done()

    clock.advance_to(2.0)
    await let_others_run()
    assert waiter.done()


async def test_waiters_continue_in_the_sequence_of_their_times() -> None:
    clock = RunClock()
    order: list[str] = []

    async def wait(name: str, seconds: float) -> None:
        await clock.sleep(seconds)
        order.append(name)

    async with asyncio.TaskGroup() as tasks:
        tasks.create_task(wait("late", 3.0))
        tasks.create_task(wait("early", 1.0))
        await let_others_run()
        clock.advance_to(5.0)

    assert order == ["early", "late"]


async def test_a_time_in_the_past_needs_no_wait() -> None:
    clock = RunClock()
    clock.advance_to(4.0)

    await clock.wait_until(3.0)

    assert clock.now == 4.0


async def test_the_clock_never_goes_back() -> None:
    clock = RunClock()
    clock.advance_to(4.0)

    clock.advance_to(3.0)

    assert clock.now == 4.0


async def test_a_waiter_that_stopped_does_not_block_the_others() -> None:
    clock = RunClock()
    stopped = asyncio.create_task(clock.wait_until(1.0))
    waiter = asyncio.create_task(clock.wait_until(1.0))
    await let_others_run()
    stopped.cancel()
    await let_others_run()

    clock.advance_to(1.0)
    await let_others_run()

    assert waiter.done()
