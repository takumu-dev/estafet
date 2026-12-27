#include "kinematics.hpp"

#include <cmath>
#include <expected>
#include <numbers>

namespace estafet::arm {
namespace {

constexpr double shoulder_height = 0.60;
constexpr double upper_arm_length = 0.45;
constexpr double forearm_length = 0.40;
// From the wrist joint to the point between the fingers that holds a part.
constexpr double tool_length = 0.20;
// The yaw joint can turn a little more than half a turn. Directly behind the arm, a small change of
// the position would otherwise change the angle from half a turn to the opposite, and the arm would
// go around its other side.
constexpr double more_than_half_a_turn = 0.1;
// Two turns are the same when they differ only because of rounded numbers.
constexpr double rounding = 1e-6;

double yaw_for(const HandPose& pose, Side side) {
    constexpr double start_of_behind = std::numbers::pi - more_than_half_a_turn;
    const double direction = std::atan2(pose.y, pose.x);
    if (side == Side::left && direction < -start_of_behind) {
        return direction + (2 * std::numbers::pi);
    }
    if (side == Side::right && direction > start_of_behind) {
        return direction - (2 * std::numbers::pi);
    }
    return direction;
}

} // namespace

std::expected<Joints, OutOfReach> joints_for(const HandPose& pose, Side side) {
    const double radius = std::hypot(pose.x, pose.y);
    const double height = pose.z + tool_length - shoulder_height;
    const double cos_elbow =
        ((radius * radius) + (height * height) - (upper_arm_length * upper_arm_length) -
         (forearm_length * forearm_length)) /
        (2 * upper_arm_length * forearm_length);
    if (std::abs(cos_elbow) > 1.0) {
        return std::unexpected{OutOfReach{}};
    }
    // 0 is a link that points up, and a positive angle leans forward.
    const double elbow = std::acos(cos_elbow);
    const double shoulder = std::atan2(radius, height) -
                            std::atan2(forearm_length * std::sin(elbow),
                                       upper_arm_length + (forearm_length * std::cos(elbow)));
    const double wrist = std::numbers::pi - shoulder - elbow;
    const double yaw = yaw_for(pose, side);
    // The hand points down, so the roll joint turns it in the opposite direction.
    const double roll = std::remainder(yaw - pose.turn, std::numbers::pi);
    return Joints{yaw, shoulder, elbow, wrist, roll};
}

Side side_between(const HandPose& origin, const HandPose& target) {
    const auto turn = [&](Side side) {
        return std::abs(yaw_for(origin, side) - yaw_for(target, side));
    };
    return turn(Side::right) < turn(Side::left) - rounding ? Side::right : Side::left;
}

HandPose hand_pose(const Joints& joints) {
    const auto [yaw, shoulder, elbow, wrist, roll] = joints;
    const double forearm = shoulder + elbow;
    const double tool = forearm + wrist;
    const double radius = (upper_arm_length * std::sin(shoulder)) +
                          (forearm_length * std::sin(forearm)) + (tool_length * std::sin(tool));
    const double height = shoulder_height + (upper_arm_length * std::cos(shoulder)) +
                          (forearm_length * std::cos(forearm)) + (tool_length * std::cos(tool));
    return {
        .x = radius * std::cos(yaw),
        .y = radius * std::sin(yaw),
        .z = height,
        .turn = yaw - roll,
    };
}

const Joints& rest_joints() {
    // The point is a constant in the reach of the arm.
    static const Joints joints = joints_for({.x = 0.40, .y = 0.0, .z = 0.90, .turn = 0.0}).value();
    return joints;
}

} // namespace estafet::arm
