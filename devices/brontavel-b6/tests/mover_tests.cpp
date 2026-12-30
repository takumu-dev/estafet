#include "mover.hpp"

#include "fakes.hpp"
#include "kinematics.hpp"
#include "orders.hpp"
#include <estafet/failure.hpp>
#include <estafet/run_clock.hpp>

#include <catch2/catch_test_macros.hpp>
#include <catch2/generators/catch_generators.hpp>
#include <catch2/matchers/catch_matchers.hpp>
#include <catch2/matchers/catch_matchers_floating_point.hpp>

#include <expected>
#include <stop_token>
#include <string>
#include <thread>
#include <utility>
#include <vector>

namespace estafet::arm {
namespace {

using Catch::Matchers::WithinAbs;
using testing::FakeHardware;

/// An arm with fake hardware.
struct Arm {
    Result<void> move(const MoveOrder& order = testing::order(1)) {
        ClockHold hold = clock.hold();
        const double start = clock.now();
        const Result<void> result = mover.move(
            order, [this](Phase phase, int picks) { phases.emplace_back(phase, picks); }, hold,
            std::stop_token{});
        // The clock goes on after the end of the hold.
        seconds = clock.now() - start;
        return result;
    }

    RunClock clock;
    FakeHardware hardware{clock};
    Mover mover{testing::arm_1(), testing::places(), hardware};
    std::vector<std::pair<Phase, int>> phases;
    double seconds{};
    // The clock goes on as soon as the arm waits.
    std::jthread ticking{[this](const std::stop_token& stop) {
        while (clock.wait_until_idle(stop) && !stop.stop_requested()) {
            clock.advance_to(clock.now() + 0.1);
        }
    }};
};

TEST_CASE("the part goes to the target, and the arm goes back to its rest position") {
    Arm arm;

    CHECK(arm.move());

    CHECK_THAT(arm.hardware.part_pose.x, WithinAbs(-0.7, 0.001));
    CHECK_THAT(arm.hardware.part_pose.y, WithinAbs(4.0, 0.001));
    CHECK(arm.hardware.joints == rest_joints());
    CHECK(arm.phases ==
          std::vector<std::pair<Phase, int>>{
              {Phase::pick, 1}, {Phase::carry, 1}, {Phase::place, 1}, {Phase::go_back, 1}});
}

TEST_CASE("the arm does not go around its front from a place behind it") {
    const std::string target = GENERATE("dock-1", "dock-2", "waiting-1");
    Arm arm;
    arm.hardware.part_pose.x = -0.7;
    arm.hardware.part_pose.y = 4.0;

    CHECK(arm.move({.number = 1, .part = "B1", .origin = "cnc-1", .target = target}));

    // The long way to each of these places needs more than 18 seconds.
    CHECK(arm.seconds < 17.0);
}

TEST_CASE("the arm tries again when a pick misses") {
    Arm arm;
    arm.hardware.misses = 2;

    CHECK(arm.move());

    CHECK(arm.hardware.closes == 3);
    CHECK(arm.phases.at(3) == std::pair{Phase::carry, 3});
}

TEST_CASE("the order fails after three picks that miss") {
    Arm arm;
    arm.hardware.misses = 10;

    CHECK(arm.move() == std::unexpected{Failure{"The arm did not get the part B1 with 3 picks."}});

    CHECK(arm.hardware.closes == 3);
    CHECK(arm.hardware.joints == rest_joints());
}

TEST_CASE("the order fails when the part falls on the way") {
    Arm arm;
    arm.hardware.slips = true;

    CHECK(arm.move() == std::unexpected{Failure{"The arm lost the part B1."}});

    CHECK(arm.hardware.joints == rest_joints());
}

TEST_CASE("the order fails when the part stays in the hand") {
    Arm arm;
    arm.hardware.is_stuck = true;

    CHECK(arm.move() == std::unexpected{Failure{"The part B1 is not in the place cnc-1."}});
}

TEST_CASE("the order fails when the world program is away") {
    Arm arm;
    arm.hardware.is_broken = true;

    CHECK(arm.move() == std::unexpected{Failure{"The world program is away."}});
}

TEST_CASE("the order fails with the reason") {
    const auto [order, reason] = GENERATE(table<MoveOrder, std::string>({
        {{.number = 1, .part = "B1", .origin = "waiting-2", .target = "cnc-1"},
         "The part B1 is not in the place waiting-2."},
        {{.number = 1, .part = "B1", .origin = "waiting-1", .target = "far-away"},
         "The point (9.00, 4.00) is out of the reach of arm-1."},
        {{.number = 1, .part = "X9", .origin = "waiting-1", .target = "cnc-1"},
         "The run has no part X9."},
    }));
    Arm arm;

    CHECK(arm.move(order) == std::unexpected{Failure{reason}});
}

} // namespace
} // namespace estafet::arm
