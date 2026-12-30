#include "orders.hpp"

#include "fakes.hpp"
#include "planned_mover.hpp"
#include <estafet/failure.hpp>
#include <estafet/order_reports.hpp>
#include <estafet/run_clock.hpp>

#include <catch2/catch_test_macros.hpp>
#include <catch2/generators/catch_generators.hpp>

#include <chrono>
#include <expected>
#include <future>
#include <memory>
#include <optional>
#include <stop_token>
#include <string>

namespace estafet::arm {
namespace {

constexpr double planned_seconds = 17.0;

/// An arm of the calculated world.
struct Arm {
    Arm() { clock.advance_to(0.5); }

    /// Does what the clock of the calculated world does for one time.
    void run_until_idle(double time) {
        clock.advance_to(time);
        REQUIRE(clock.wait_until_idle(std::stop_token{}));
    }

    std::future<MoveEnd> end_of(int number) {
        const auto end = std::make_shared<std::promise<MoveEnd>>();
        orders.follow(number, {
                                  .on_phase = [](Phase, int) {},
                                  .on_end = [end](const MoveEnd& value) { end->set_value(value); },
                              });
        return end->get_future();
    }

    RunClock clock;
    testing::FakePlaces places;
    PlannedMover mover{places, planned_seconds};
    Orders orders{clock,
                  [this](const MoveOrder& order, const Orders::Progress&, ClockHold& hold,
                         const std::stop_token& stop) { return mover.move(order, hold, stop); },
                  [](const MoveOrder&, const std::string&) {}};
};

bool is_open(const std::future<MoveEnd>& end) {
    return end.wait_for(std::chrono::seconds{0}) != std::future_status::ready;
}

TEST_CASE("a planned move takes exactly the planned time") {
    Arm arm;
    REQUIRE(arm.orders.submit(testing::order(1)));
    auto end = arm.end_of(1);

    arm.run_until_idle(0.5);
    arm.run_until_idle(17.0);
    CHECK(is_open(end));
    CHECK(arm.places.parts.at("waiting-1") == "B1");
    arm.run_until_idle(17.5);

    CHECK(end.get() == MoveEnd{.failure = std::nullopt, .accepted_at = 0.5, .ended_at = 17.5});
    CHECK(arm.places.parts.at("cnc-1") == "B1");
}

TEST_CASE("a part that is not there is a failure") {
    Arm arm;
    MoveOrder order = testing::order(1);
    order.part = "B2";
    REQUIRE(arm.orders.submit(order));

    CHECK(arm.end_of(1).get().failure == Failure{"The part B2 is not in the place waiting-1."});
}

TEST_CASE("a world without an answer is a failure") {
    Arm arm;
    REQUIRE(arm.orders.submit(testing::order(1)));
    arm.run_until_idle(0.5);
    arm.places.is_away = true;

    arm.run_until_idle(17.5);

    CHECK(arm.end_of(1).get().failure == Failure{"The world is away."});
}

TEST_CASE("the clock gets the number of reports of the last order") {
    Arm arm;
    CHECK(arm.orders.take_new_reports() == std::nullopt);
    REQUIRE(arm.orders.submit(testing::order(7)));
    arm.run_until_idle(0.5);
    CHECK(arm.orders.take_new_reports() == OrderReports{.number = 7, .count = 1});
    CHECK(arm.orders.take_new_reports() == std::nullopt);

    arm.run_until_idle(17.5);
    CHECK(arm.orders.take_new_reports() == OrderReports{.number = 7, .count = 2});
}

TEST_CASE("the same order number does not do the work again") {
    Arm arm;
    REQUIRE(arm.orders.submit(testing::order(1)));
    arm.run_until_idle(0.5);
    arm.run_until_idle(17.5);
    arm.places.parts = {{"waiting-1", "B1"}};

    REQUIRE(arm.orders.submit(testing::order(1)));
    arm.run_until_idle(40.0);

    CHECK(arm.end_of(1).get().ended_at == 17.5);
    CHECK(arm.places.parts.at("waiting-1") == "B1");
}

TEST_CASE("the arm refuses a second order while it is busy") {
    Arm arm;
    REQUIRE(arm.orders.submit(testing::order(7)));

    CHECK(arm.orders.submit(testing::order(8)) ==
          std::unexpected{Failure{"The arm is busy with the order 7."}});

    // The refused number is free, so the scheduler can use it later.
    arm.run_until_idle(0.5);
    arm.run_until_idle(17.5);
    CHECK(arm.orders.submit(testing::order(8)));
}

TEST_CASE("the arm refuses an order number that is not positive") {
    Arm arm;

    CHECK(arm.orders.submit(testing::order(GENERATE(0, -3))) ==
          std::unexpected{Failure{"The order number is not positive."}});
}

TEST_CASE("the active order ends before the program stops") {
    Arm arm;
    REQUIRE(arm.orders.submit(testing::order(1)));
    arm.run_until_idle(0.5);
    auto stopping =
        std::async(std::launch::async, [&] { arm.orders.stop(std::chrono::seconds{10}); });

    arm.run_until_idle(17.5);
    stopping.get();

    CHECK(arm.end_of(1).get().failure == std::nullopt);
    CHECK(arm.orders.submit(testing::order(2)) ==
          std::unexpected{Failure{"The arm program stops."}});
}

TEST_CASE("an order that does not end is failed when the program stops") {
    Arm arm;
    REQUIRE(arm.orders.submit(testing::order(1)));
    auto end = arm.end_of(1);

    arm.orders.stop(std::chrono::milliseconds{10});

    CHECK(end.get().failure == Failure{"The arm program stopped."});
}

} // namespace
} // namespace estafet::arm
