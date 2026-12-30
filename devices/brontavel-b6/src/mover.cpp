#include "mover.hpp"

#include "kinematics.hpp"
#include "orders.hpp"
#include <estafet/failure.hpp>
#include <estafet/run_clock.hpp>

#include <algorithm>
#include <cmath>
#include <cstddef>
#include <expected>
#include <format>
#include <functional>
#include <stop_token>
#include <string>
#include <utility>

namespace estafet::arm {
namespace {

constexpr int max_picks = 3;
// With 30 N, some parts tilt between the fingers.
constexpr double close_force = 60.0;
constexpr double open_force = -10.0;
constexpr double close_seconds = 0.5;
constexpr double open_seconds = 0.4;
// The fastest joint speeds, in radians per second.
constexpr double travel_speed = 1.2;
constexpr double vertical_speed = 0.6;
constexpr double min_seconds = 0.3;
// The highest speed of a smooth movement is this much more than its average speed.
constexpr double peak_to_average = 1.875;
// The part falls the last 3 mm, so that the arm does not push it into the surface.
constexpr double release_height = 0.058;
// How far a part can be from the center of its place, and from the correct point in the hand.
constexpr double place_tolerance = 0.05;
constexpr double hold_tolerance = 0.03;
// How far the lower side of a part can be from the surface.
constexpr double height_tolerance = 0.02;

/// Where the hand must go, seen from above.
struct Target {
    double x{};
    double y{};
    double turn{};
};

Target above(const PartPose& part) { return {.x = part.x, .y = part.y, .turn = part.turn}; }

Target above(const Place& place) { return {.x = place.x, .y = place.y, .turn = place.turn}; }

double lower_side(const PartPose& part) { return part.z - (part.height / 2); }

} // namespace

/// The steps of one order. Each step after a failure gives the same failure back.
class Mover::Movement {
  public:
    Movement(Mover& mover, Side side, ClockHold& hold, std::stop_token stop)
        : mover_{&mover}, side_{side}, hold_{&hold}, stop_{std::move(stop)} {}

    /// Tries to take a part. Returns how many picks were necessary.
    [[nodiscard]] Result<int> pick(const std::string& part, const std::string& origin,
                                   const Orders::Progress& progress) {
        for (int picks = 1; picks <= max_picks; ++picks) {
            progress(Phase::pick, picks);
            const Result<bool> holds_part = try_pick(part, origin);
            if (!holds_part) {
                return std::unexpected{holds_part.error()};
            }
            if (*holds_part) {
                return picks;
            }
        }
        return std::unexpected{Failure{
            std::format("The arm did not get the part {} with {} picks.", part, max_picks),
        }};
    }

    [[nodiscard]] Result<void> put(const std::string& part, const std::string& target,
                                   const std::function<void(Phase)>& progress) {
        const Place& place = mover_->places_.at(target);
        progress(Phase::carry);
        const Result<bool> holds_part =
            go_to(above(place), place.z + travel_height, travel_speed).and_then([&] {
                return holds(part);
            });
        if (!holds_part) {
            return std::unexpected{holds_part.error()};
        }
        if (!*holds_part) {
            return std::unexpected{Failure{std::format("The arm lost the part {}.", part)}};
        }
        progress(Phase::place);
        return go_to(above(place), place.z + release_height, vertical_speed)
            .and_then([&] { return open(); })
            .and_then([&] { return go_to(above(place), place.z + travel_height, vertical_speed); })
            .and_then([&] { return part_in(target, part); })
            .transform([&](const PartPose&) { progress(Phase::go_back); });
    }

    [[nodiscard]] Result<void> open() { return use_fingers(open_force, open_seconds); }

    [[nodiscard]] Result<void> go(const Joints& target, double speed) {
        double way = 0.0;
        for (std::size_t joint = 0; joint < target.size(); ++joint) {
            way = std::max(way, std::abs(target.at(joint) - mover_->target_.at(joint)));
        }
        const double seconds = std::max(min_seconds, peak_to_average * way / speed);
        return mover_->link_->move_joints(target, seconds, stop_)
            .transform([&](const Joints& real) {
                mover_->target_ = target;
                mover_->hand_ = hand_pose(real);
                mover_->hand_.x += mover_->arm_.x;
                mover_->hand_.y += mover_->arm_.y;
            });
    }

  private:
    [[nodiscard]] Result<bool> try_pick(const std::string& part, const std::string& origin) {
        const Result<PartPose> pose = part_in(origin, part);
        if (!pose) {
            return std::unexpected{pose.error()};
        }
        const double surface = mover_->places_.at(origin).z;
        return open()
            .and_then([&] { return go_to(above(*pose), surface + travel_height, travel_speed); })
            .and_then([&] { return go_to(above(*pose), surface + grip_height, vertical_speed); })
            .and_then([&] { return use_fingers(close_force, close_seconds); })
            .and_then([&] { return go_to(above(*pose), surface + travel_height, vertical_speed); })
            .and_then([&] { return holds(part); });
    }

    /// Returns the real position of a part that must be in a place.
    [[nodiscard]] Result<PartPose> part_in(const std::string& name, const std::string& part) {
        const Place& place = mover_->places_.at(name);
        return mover_->link_->part(part, stop_).and_then([&](PartPose pose) -> Result<PartPose> {
            const double distance = std::hypot(pose.x - place.x, pose.y - place.y);
            const double height = lower_side(pose) - place.z;
            if (distance > place_tolerance || std::abs(height) > height_tolerance) {
                return std::unexpected{
                    Failure{std::format("The part {} is not in the place {}.", part, name)}};
            }
            return pose;
        });
    }

    /// Tells if the part is between the fingers.
    [[nodiscard]] Result<bool> holds(const std::string& part) {
        return mover_->link_->part(part, stop_).transform([&](const PartPose& pose) {
            const HandPose& hand = mover_->hand_;
            return std::hypot(pose.x - hand.x, pose.y - hand.y) <= hold_tolerance &&
                   std::abs(hand.z - grip_height - lower_side(pose)) <= hold_tolerance;
        });
    }

    /// Puts the hand at a point. The fingers close across the long side of the part.
    [[nodiscard]] Result<void> go_to(const Target& target, double z, double speed) {
        const auto joints = joints_for(
            {
                .x = target.x - mover_->arm_.x,
                .y = target.y - mover_->arm_.y,
                .z = z,
                .turn = target.turn,
            },
            side_);
        if (!joints) {
            return std::unexpected{Failure{
                std::format("The point ({:.2f}, {:.2f}) is out of the reach of {}.", target.x,
                            target.y, mover_->arm_.name),
            }};
        }
        return go(*joints, speed);
    }

    [[nodiscard]] Result<void> use_fingers(double force, double seconds) {
        return mover_->link_->set_finger_force(force, stop_).and_then([&] -> Result<void> {
            if (!hold_->sleep(seconds, stop_)) {
                return std::unexpected{Failure{"The arm stopped."}};
            }
            return {};
        });
    }

    Mover* mover_;
    Side side_;
    ClockHold* hold_;
    std::stop_token stop_;
};

Mover::Mover(ArmBase arm, Places places, WorldLink& link)
    : arm_{std::move(arm)}, places_{std::move(places)}, link_{&link}, target_{rest_joints()} {}

Side Mover::side_of(const MoveOrder& order) const {
    const auto from_arm = [this](const std::string& name) {
        const Place& place = places_.at(name);
        return HandPose{.x = place.x - arm_.x, .y = place.y - arm_.y};
    };
    return side_between(from_arm(order.origin), from_arm(order.target));
}

Result<void> Mover::move(const MoveOrder& order, const Orders::Progress& progress, ClockHold& hold,
                         const std::stop_token& stop) {
    Movement movement{*this, side_of(order), hold, stop};
    const Result<void> result =
        movement.pick(order.part, order.origin, progress).and_then([&](int picks) {
            return movement.put(order.part, order.target,
                                [&](Phase phase) { progress(phase, picks); });
        });
    if (!result) {
        // The arm must not stay in the way of others after a failure. The first failure is the
        // important one, so a second failure has no effect.
        [[maybe_unused]] const Result<void> opened = movement.open();
    }
    const Result<void> way_back = movement.go(rest_joints(), travel_speed);
    return result ? way_back : result;
}

} // namespace estafet::arm
