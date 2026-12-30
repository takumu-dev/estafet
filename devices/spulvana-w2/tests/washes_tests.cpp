#include "washes.hpp"

#include "fakes.hpp"
#include <estafet/failure.hpp>

#include <catch2/catch_test_macros.hpp>
#include <nlohmann/json.hpp>
#include <nlohmann/json_fwd.hpp>

#include <chrono>
#include <expected>
#include <sstream>
#include <string>
#include <thread>
#include <vector>

namespace estafet::wash {
namespace {

using testing::TestWash;

TEST_CASE("a wash is ready before its first order") {
    const TestWash wash;

    CHECK(wash.washes.status() == WashStatus{});
}

TEST_CASE("a wash shows the remaining time, and then the end") {
    TestWash wash;

    REQUIRE(wash.washes.start({.number = 7, .program = 4}));
    CHECK(wash.washes.status() ==
          WashStatus{.state = WashState::running, .remaining_seconds = 180.0, .order = 7});
    wash.end_order_at(200.5);
    CHECK(wash.washes.status().remaining_seconds == 79.5);
    wash.end_order_at(280.0);

    CHECK(wash.washes.status() == WashStatus{.state = WashState::done, .order = 7});
    CHECK(wash.states() == std::vector{WashState::running, WashState::done});
}

TEST_CASE("each log line of an order has its part and its number") {
    TestWash wash;
    wash.place.is_away = true;
    REQUIRE_FALSE(wash.washes.start({.number = 7, .program = 4}));
    wash.place.is_away = false;
    REQUIRE(wash.washes.start({.number = 7, .program = 4}));
    wash.end_order_at(280.0);

    std::vector<std::string> parts;
    std::istringstream lines{wash.output.str()};
    for (std::string line; std::getline(lines, line);) {
        const auto fields = nlohmann::json::parse(line);
        CHECK(fields.at("order") == 7);
        parts.push_back(fields.value("part", ""));
    }
    CHECK(parts == std::vector<std::string>{"", "A1", "A1"});
}

TEST_CASE("the clock stands still until the wash knows the end") {
    TestWash wash;
    REQUIRE(wash.washes.start({.number = 7, .program = 4}));
    REQUIRE(wash.clock.wait_until_idle({}));
    REQUIRE(wash.clock.take_worked());

    wash.clock.advance_to(280.0);
    REQUIRE(wash.clock.wait_until_idle({}));

    CHECK(wash.clock.take_worked());
    CHECK(wash.washes.status().state == WashState::done);
}

TEST_CASE("the plan of the scenario can make a wash longer") {
    TestWash wash;
    wash.place.extra_seconds = 20.0;

    REQUIRE(wash.washes.start({.number = 7, .program = 4}));

    CHECK(wash.washes.status().remaining_seconds == 200.0);
}

TEST_CASE("a problem during the work makes a wash longer") {
    TestWash wash;
    wash.place.delays = {180.0, 5.0};
    REQUIRE(wash.washes.start({.number = 7, .program = 4}));

    wash.end_order_at(280.0);
    wash.end_order_at(460.0);
    CHECK(wash.washes.status() == WashStatus{.state = WashState::running, .order = 7});
    wash.end_order_at(465.0);

    CHECK(wash.washes.status() == WashStatus{.state = WashState::done, .order = 7});
}

TEST_CASE("a wash fails when nobody knows if it can end") {
    TestWash wash;
    wash.place.delays = {std::unexpected{Failure{"The world is away."}}};
    REQUIRE(wash.washes.start({.number = 7, .program = 4}));

    wash.end_order_at(280.0);

    CHECK(wash.washes.status() == WashStatus{.state = WashState::failed, .order = 7});
}

TEST_CASE("the same order number does not start the wash again") {
    TestWash wash;
    REQUIRE(wash.washes.start({.number = 7, .program = 4}));
    wash.end_order_at(150.0);

    REQUIRE(wash.washes.start({.number = 7, .program = 4}));
    CHECK(wash.washes.status().remaining_seconds == 130.0);
    wash.end_order_at(280.0);
    REQUIRE(wash.washes.start({.number = 7, .program = 4}));

    CHECK(wash.washes.status() == WashStatus{.state = WashState::done, .order = 7});
    CHECK(wash.place.started == std::vector{7});
}

TEST_CASE("an earlier order that comes again shows its own end") {
    TestWash wash;
    for (const int number : {7, 8}) {
        REQUIRE(wash.washes.start({.number = number, .program = 4}));
        wash.end_order_at(wash.clock.now() + 180.0);
    }

    REQUIRE(wash.washes.start({.number = 7, .program = 4}));

    CHECK(wash.washes.status() == WashStatus{.state = WashState::done, .order = 7});
    CHECK(wash.place.started == std::vector{7, 8});
}

TEST_CASE("a wash refuses a second order while it works") {
    TestWash wash;
    REQUIRE(wash.washes.start({.number = 7, .program = 4}));

    REQUIRE(wash.washes.start({.number = 8, .program = 1}));

    CHECK(wash.washes.status() == WashStatus{.state = WashState::running,
                                             .remaining_seconds = 180.0,
                                             .order = 7,
                                             .last_refusal = Refusal::busy});
}

TEST_CASE("a refused order can come again when the reason is away") {
    TestWash wash;
    wash.place.part_name = "";

    REQUIRE(wash.washes.start({.number = 7, .program = 4}));
    CHECK(wash.washes.status() == WashStatus{.last_refusal = Refusal::no_part});
    wash.place.part_name = "A1";
    REQUIRE(wash.washes.start({.number = 7, .program = 9}));
    CHECK(wash.washes.status() == WashStatus{.last_refusal = Refusal::unknown_program});
    REQUIRE(wash.washes.start({.number = 7, .program = 4}));

    CHECK(wash.washes.status() ==
          WashStatus{.state = WashState::running, .remaining_seconds = 180.0, .order = 7});
}

TEST_CASE("a wash that cannot look for the part makes no decision") {
    TestWash wash;
    wash.place.is_away = true;
    CHECK(wash.washes.start({.number = 7, .program = 4}) ==
          std::unexpected{Failure{"The world is away."}});
    wash.place.is_away = false;
    wash.place.is_away_for_start = true;
    CHECK_FALSE(wash.washes.start({.number = 7, .program = 4}));

    CHECK(wash.washes.status() == WashStatus{});
    CHECK(wash.states().empty());
}

TEST_CASE("a stop waits for the active order") {
    TestWash wash;
    REQUIRE(wash.washes.start({.number = 7, .program = 4}));
    const std::jthread time{[&] {
        std::this_thread::sleep_for(std::chrono::milliseconds{20});
        wash.clock.advance_to(280.0);
    }};

    // This limit is longer than the limit of a test.
    wash.washes.stop(std::chrono::minutes{10});

    CHECK(wash.washes.status() == WashStatus{.state = WashState::done, .order = 7});
}

TEST_CASE("an order that takes too long after the stop is failed") {
    TestWash wash;
    REQUIRE(wash.washes.start({.number = 7, .program = 4}));

    wash.washes.stop(std::chrono::milliseconds{10});

    CHECK(wash.washes.status() == WashStatus{.state = WashState::failed, .order = 7});
    CHECK(wash.states() == std::vector{WashState::running, WashState::failed});
}

TEST_CASE("a wash that stops accepts no new order") {
    TestWash wash;
    // The program stops while the wash looks for the part.
    wash.place.on_question = [&] { wash.washes.stop(std::chrono::seconds{0}); };

    CHECK(wash.washes.start({.number = 7, .program = 4}) ==
          std::unexpected{Failure{"The wash program stops."}});
    CHECK(wash.washes.status() == WashStatus{});
}

} // namespace
} // namespace estafet::wash
