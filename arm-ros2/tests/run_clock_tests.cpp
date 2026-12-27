#include "run_clock.hpp"

#include <catch2/catch_test_macros.hpp>

#include <atomic>
#include <optional>
#include <stop_token>
#include <thread>
#include <utility>

namespace estafet::arm {
namespace {

TEST_CASE("the clock never goes back") {
    RunClock clock;
    clock.advance_to(2.0);
    clock.advance_to(1.0);

    CHECK(clock.now() == 2.0);
}

TEST_CASE("a wait for a time ends when the clock shows it") {
    RunClock clock;
    std::atomic<bool> is_awake{false};
    std::jthread waiting{
        [&](const std::stop_token& stop) { is_awake = clock.wait_until(1.0, stop); }};

    clock.advance_to(0.5);
    CHECK_FALSE(is_awake);
    clock.advance_to(1.0);
    waiting.join();

    CHECK(is_awake);
}

TEST_CASE("a stop ends a wait") {
    RunClock clock;
    std::stop_source stop;
    std::atomic<bool> is_awake{true};
    std::jthread waiting{[&] { is_awake = clock.wait_until(1.0, stop.get_token()); }};

    stop.request_stop();
    waiting.join();

    CHECK_FALSE(is_awake);
}

TEST_CASE("the clock is idle while its work waits for a later time") {
    RunClock clock;
    const std::stop_token never;
    std::atomic<bool> is_done{false};
    const std::jthread working{[&, hold = std::optional{clock.hold()}] mutable {
        is_done = hold->sleep(1.0, never) && hold->sleep(1.0, never);
        hold.reset();
    }};
    REQUIRE(clock.wait_until_idle(never));

    // The work has the hold again before anybody can see an idle clock.
    clock.advance_to(1.0);
    REQUIRE(clock.wait_until_idle(never));
    CHECK_FALSE(is_done);
    clock.advance_to(2.0);
    REQUIRE(clock.wait_until_idle(never));

    CHECK(is_done);
}

TEST_CASE("the clock tells once that there was work") {
    RunClock clock;
    CHECK_FALSE(clock.take_worked());

    static_cast<void>(clock.hold());

    CHECK(clock.take_worked());
    CHECK_FALSE(clock.take_worked());
}

TEST_CASE("a hold that moves to a different owner stays one hold") {
    RunClock clock;
    const std::stop_source stopped;
    stopped.request_stop();
    {
        ClockHold first = clock.hold();
        const ClockHold second = std::move(first);
        CHECK_FALSE(clock.wait_until_idle(stopped.get_token()));
    }

    CHECK(clock.wait_until_idle(stopped.get_token()));
}

} // namespace
} // namespace estafet::arm
