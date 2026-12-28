#pragma once

#include "kinematics.hpp"
#include "orders.hpp"
#include <estafet/failure.hpp>
#include <estafet/run_clock.hpp>

#include <functional>
#include <map>
#include <stop_token>
#include <string>

namespace estafet::arm {

/// The real center of a part, the direction of its long side, and its height.
struct PartPose {
    double x{};
    double y{};
    double z{};
    double turn{};
    double height{};

    bool operator==(const PartPose&) const = default;
};

/// The hardware of the arm.
class WorldLink {
  public:
    WorldLink() = default;
    WorldLink(const WorldLink&) = delete;
    WorldLink(WorldLink&&) = delete;
    WorldLink& operator=(const WorldLink&) = delete;
    WorldLink& operator=(WorldLink&&) = delete;
    virtual ~WorldLink() = default;

    /// Moves the joints, and returns their real positions at the end.
    [[nodiscard]] virtual Result<Joints> move_joints(const Joints& target, double seconds,
                                                     const std::stop_token& stop) = 0;

    /// Closes the fingers with a positive force in newtons, or opens them with a negative force.
    [[nodiscard]] virtual Result<void> set_finger_force(double force,
                                                        const std::stop_token& stop) = 0;

    /// Reads the real position of a part.
    [[nodiscard]] virtual Result<PartPose> part(const std::string& name,
                                                const std::stop_token& stop) = 0;
};

/// A place for one part. z is the height of the surface, and turn is in radians.
struct Place {
    double x{};
    double y{};
    double z{};
    double turn{};

    bool operator==(const Place&) const = default;
};

/// The places in the reach of one arm, by their names.
using Places = std::map<std::string, Place>;

/// The name of an arm, and the position of its base on the floor.
struct ArmBase {
    std::string name;
    double x{};
    double y{};
};

/// Moves parts between the places of one arm.
class Mover {
  public:
    Mover(ArmBase arm, Places places, WorldLink& link);

    /// Does one order. The places in the order must exist.
    [[nodiscard]] Result<void> move(const MoveOrder& order, const Orders::Progress& progress,
                                    ClockHold& hold, const std::stop_token& stop);

  private:
    class Movement;

    /// Returns the side of the arm where the two places are. For a place behind the arm, the arm
    /// turns to this side, and then it does not go around its front with the part.
    [[nodiscard]] Side side_of(const MoveOrder& order) const;

    ArmBase arm_;
    Places places_;
    WorldLink* link_;
    // Where the arm must be, and where its hand really is in the frame of the factory.
    Joints target_;
    HandPose hand_;
};

} // namespace estafet::arm
