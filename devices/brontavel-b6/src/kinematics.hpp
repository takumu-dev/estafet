#pragma once

#include <array>
#include <cstdint>
#include <expected>

/// The shape of the arm model, and the joint positions for a point in its reach.
///
/// The hand always points down. Lengths are in metres and angles in radians. Points are in the
/// frame of the arm: the origin is on the floor under the arm. The examples in api/world/ are
/// correct for this code and for the 3D world.
namespace estafet::arm {

/// The point between the fingers is this high above a surface when the fingers close.
inline constexpr double grip_height = 0.055;
/// A part in the hand must go over the parts in the other places.
inline constexpr double travel_height = 0.25;

/// The positions of the joints yaw, shoulder, elbow, wrist and roll.
using Joints = std::array<double, 5>;

/// The point between the fingers. The fingers close along the direction `turn` + 90 degrees.
struct HandPose {
    double x{};
    double y{};
    double z{};
    double turn{};

    bool operator==(const HandPose&) const = default;
};

/// The side to which the yaw joint turns for a point directly behind the arm.
enum class Side : std::uint8_t { left, right };

/// The arm cannot put its hand at this point.
struct OutOfReach {
    bool operator==(const OutOfReach&) const = default;
};

/// Returns the joint positions that put the hand at a pose, with the elbow up. The hand is the same
/// after half a turn, so the roll joint uses the smaller angle.
[[nodiscard]] std::expected<Joints, OutOfReach> joints_for(const HandPose& pose,
                                                           Side side = Side::left);

/// Returns the side with the shorter turn between two points. The side is important only when one
/// of the points is directly behind the arm.
[[nodiscard]] Side side_between(const HandPose& origin, const HandPose& target);

/// Returns where the hand is with these joint positions.
[[nodiscard]] HandPose hand_pose(const Joints& joints);

/// Returns where the arm is before the run and after each order.
[[nodiscard]] const Joints& rest_joints();

} // namespace estafet::arm
