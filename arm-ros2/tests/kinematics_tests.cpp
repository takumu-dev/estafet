#include "kinematics.hpp"

#include <catch2/catch_message.hpp>
#include <catch2/catch_test_macros.hpp>
#include <catch2/generators/catch_generators.hpp>
#include <catch2/matchers/catch_matchers.hpp>
#include <catch2/matchers/catch_matchers_floating_point.hpp>
#include <nlohmann/json.hpp>
#include <nlohmann/json_fwd.hpp>

#include <cmath>
#include <cstddef>
#include <fstream>
#include <numbers>

namespace estafet::arm {
namespace {

using Catch::Matchers::WithinAbs;

TEST_CASE("the joints are the same as in the examples of the world program") {
    std::ifstream file{ESTAFET_API_DIR "/world/arm-poses.json"};
    for (const auto& example : nlohmann::json::parse(file).at("examples")) {
        CAPTURE(example.dump());
        const auto& pose = example.at("pose");
        const auto joints = joints_for(
            {.x = pose.at("x"), .y = pose.at("y"), .z = pose.at("z"), .turn = pose.at("turn")});

        REQUIRE(joints.has_value() == !example.at("joints").is_null());
        for (std::size_t joint = 0; joints && joint < joints->size(); ++joint) {
            CHECK_THAT(joints->at(joint),
                       WithinAbs(example.at("joints").at(joint).get<double>(), 1e-6));
        }
    }
}

TEST_CASE("the arm turns to the given side for a point behind it") {
    const HandPose behind{.x = -0.7, .y = GENERATE(-0.01, 0.0, 0.01), .z = 0.6, .turn = 0.0};

    CHECK_THAT(joints_for(behind, Side::left).value().front(), WithinAbs(std::numbers::pi, 0.02));
    CHECK_THAT(joints_for(behind, Side::right).value().front(), WithinAbs(-std::numbers::pi, 0.02));
}

TEST_CASE("the side has no effect for other points") {
    const HandPose dock{.x = -0.35, .y = -0.65, .z = 0.6, .turn = 0.0};

    CHECK(joints_for(dock, Side::left) == joints_for(dock, Side::right));
}

TEST_CASE("the side gives the shorter turn between two points") {
    const HandPose behind{.x = -0.7, .y = 0.0};

    CHECK(side_between(behind, {.x = 0.0, .y = 0.55}) == Side::left);
    CHECK(side_between(behind, {.x = -0.35, .y = -0.65}) == Side::right);
    CHECK(side_between({.x = 0.35, .y = -0.65}, behind) == Side::right);
    // Only the target is directly behind the arm, and the origin is a little to the left.
    CHECK(side_between({.x = -0.6, .y = 0.065}, {.x = -0.7, .y = -0.069}) == Side::left);
    CHECK(side_between(behind, behind) == Side::left);
    CHECK(side_between({.x = 0.7, .y = 0.0}, {.x = 0.0, .y = -0.55}) == Side::left);
}

TEST_CASE("the hand is where the joints put it") {
    const HandPose pose{.x = -0.6, .y = 0.3, .z = 0.505, .turn = 0.4};

    const HandPose result = hand_pose(joints_for(pose).value());

    CHECK_THAT(result.x, WithinAbs(pose.x, 1e-9));
    CHECK_THAT(result.y, WithinAbs(pose.y, 1e-9));
    CHECK_THAT(result.z, WithinAbs(pose.z, 1e-9));
    // The hand is the same after half a turn.
    CHECK_THAT(std::remainder(result.turn - pose.turn, std::numbers::pi), WithinAbs(0.0, 1e-9));
}

} // namespace
} // namespace estafet::arm
