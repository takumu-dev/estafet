#pragma once

#include "kinematics.hpp"
#include "mover.hpp"
#include "orders.hpp"
#include "planned_mover.hpp"
#include <estafet/run_clock.hpp>

#include <algorithm>
#include <atomic>
#include <cmath>
#include <map>
#include <stop_token>
#include <string>

namespace estafet::arm::testing {

inline constexpr double surface = 0.45;
inline constexpr double part_height = 0.08;

inline ArmBase arm_1() { return {.name = "arm-1", .x = 0.0, .y = 4.0}; }

inline Places places() {
    return {
        {"waiting-1", {.x = -0.075, .y = 4.7, .z = surface, .turn = 0.0}},
        {"waiting-2", {.x = 0.075, .y = 4.7, .z = surface, .turn = 0.0}},
        {"cnc-1", {.x = -0.7, .y = 4.0, .z = surface, .turn = 1.5708}},
        {"dock-1", {.x = -0.35, .y = 3.35, .z = surface, .turn = 1.5708}},
        {"dock-2", {.x = 0.35, .y = 3.35, .z = surface, .turn = 1.5708}},
        {"far-away", {.x = 9.0, .y = 4.0, .z = surface, .turn = 0.0}},
    };
}

inline MoveOrder order(int number) {
    return {.number = number, .part = "B1", .origin = "waiting-1", .target = "cnc-1"};
}

/// An arm and one part, without physics. The fingers hold a part when they close around it.
struct FakeHardware final : WorldLink {
    explicit FakeHardware(RunClock& run_clock) : clock{&run_clock} {}

    Result<Joints> move_joints(const Joints& target, double seconds,
                               const std::stop_token& /*stop*/) override {
        if (is_broken) {
            return std::unexpected{Failure{"The world program is away."}};
        }
        clock->advance_to(clock->now() + seconds);
        const bool is_sideways = std::abs(joints.front() - target.front()) > 0.1;
        joints = target;
        if (holds && slips && is_sideways) {
            drop();
        } else if (holds) {
            const HandPose hand = hand_in_factory();
            part_pose.x = hand.x;
            part_pose.y = hand.y;
            part_pose.z = hand.z - grip_height + (part_height / 2);
        }
        return joints;
    }

    Result<void> set_finger_force(double force, const std::stop_token& /*stop*/) override {
        if (is_broken) {
            return std::unexpected{Failure{"The world program is away."}};
        }
        if (force < 0) {
            if (!is_stuck) {
                drop();
            }
            return {};
        }
        ++closes;
        const HandPose hand = hand_in_factory();
        const bool is_there = std::abs(part_pose.x - hand.x) < 0.01 &&
                              std::abs(part_pose.y - hand.y) < 0.01 &&
                              hand.z < surface + part_height;
        holds = is_there && misses == 0;
        misses = std::max(0, misses - 1);
        return {};
    }

    Result<PartPose> part(const std::string& name, const std::stop_token& /*stop*/) override {
        if (name != "B1") {
            return std::unexpected{Failure{"The run has no part " + name + "."}};
        }
        return part_pose;
    }

    // The part is not exactly in the middle of its place.
    PartPose part_pose{
        .x = -0.055,
        .y = 4.69,
        .z = surface + (part_height / 2),
        .turn = 0.0,
        .height = part_height,
    };
    Joints joints{rest_joints()};
    int closes{};
    // The next picks that miss the part.
    int misses{};
    // The part falls when the arm carries it.
    bool slips{};
    // The fingers do not open.
    bool is_stuck{};
    bool is_broken{};

    [[nodiscard]] HandPose hand_in_factory() const {
        HandPose hand = hand_pose(joints);
        hand.x += arm_1().x;
        hand.y += arm_1().y;
        return hand;
    }

    void drop() {
        if (holds) {
            holds = false;
            part_pose.z = surface + (part_height / 2);
        }
    }

    RunClock* clock;
    bool holds{};
};

/// The places of the calculated world.
struct FakePlaces final : PlacesLink {
    Result<std::string> part_in(const std::string& place,
                                const std::stop_token& /*stop*/) override {
        if (is_away) {
            return std::unexpected{Failure{"The world is away."}};
        }
        const auto part = parts.find(place);
        return part == parts.end() ? "" : part->second;
    }

    Result<void> put_part(const std::string& part, const std::string& place,
                          const std::stop_token& /*stop*/) override {
        if (is_away) {
            return std::unexpected{Failure{"The world is away."}};
        }
        std::erase_if(parts, [&](const auto& entry) { return entry.second == part; });
        parts[place] = part;
        return {};
    }

    // Read it only when no order is active.
    std::map<std::string, std::string> parts{{"waiting-1", "B1"}};
    std::atomic<bool> is_away{false};
};

} // namespace estafet::arm::testing
