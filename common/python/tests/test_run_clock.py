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


async def test_the_clock_is_idle_when_all_work_ended() -> None:
    clock = RunClock()
    hold = clock.hold()
    other = clock.hold()
    idle = asyncio.create_task(clock.wait_until_idle())

    hold.release()
    # A second release does not end the work of a different one.
    hold.release()
    await let_others_run()
    assert not idle.done()

    other.release()
    await let_others_run()
    assert idle.done()


async def test_the_clock_is_idle_while_all_work_waits_for_a_later_time() -> None:
    clock = RunClock()
    ends: list[float] = []

    async def work() -> None:
        with clock.hold() as hold:
            await hold.sleep(2.0)
            # The clock does not wait for the time of the computer, only for this work.
            await let_others_run()
            ends.append(clock.now)

    task = asyncio.create_task(work())
    await let_others_run()
    await clock.wait_until_idle()
    assert ends == []

    clock.advance_to(2.0)
    await clock.wait_until_idle()

    assert ends == [2.0]
    await task


async def test_a_stopped_wait_does_not_leave_the_clock_busy() -> None:
    clock = RunClock()

    async def work() -> None:
        with clock.hold() as hold:
            await hold.sleep(2.0)

    task = asyncio.create_task(work())
    await let_others_run()
    task.cancel()
    await let_others_run()

    clock.advance_to(2.0)
    async with asyncio.timeout(1):
        await clock.wait_until_idle()


async def test_the_clock_knows_if_there_was_work_since_the_last_question() -> None:
    clock = RunClock()
    assert not clock.take_worked()

    clock.hold().release()

    assert clock.take_worked()
    assert not clock.take_worked()


async def test_a_wake_is_also_work() -> None:
    clock = RunClock()

    async def work() -> None:
        with clock.hold() as hold:
            await hold.sleep(1.0)

    task = asyncio.create_task(work())
    await let_others_run()
    assert clock.take_worked()

    clock.advance_to(0.5)
    assert not clock.take_worked()
    clock.advance_to(1.0)
    assert clock.take_worked()
    await task
