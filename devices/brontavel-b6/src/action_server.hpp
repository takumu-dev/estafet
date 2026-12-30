#pragma once

#include "mover.hpp"
#include "orders.hpp"
#include <estafet/failure.hpp>

#include <rclcpp/node.hpp>
#include <rclcpp_action/types.hpp>

#include <map>
#include <memory>

/// The API of the arm for the scheduler. See api/arm-ros2/README.md.
namespace estafet::arm {

/// Serves the action `move_part` in the namespace of a node.
class ActionServer {
  public:
    /// The executor of the node must have one thread. The orders and the places must live longer
    /// than this executor.
    ActionServer(const std::shared_ptr<rclcpp::Node>& node, Orders& orders, const Places& places);
    ActionServer(const ActionServer&) = delete;
    ActionServer(ActionServer&&) = delete;
    ActionServer& operator=(const ActionServer&) = delete;
    ActionServer& operator=(ActionServer&&) = delete;
    ~ActionServer() = default;

  private:
    /// The goals that the client gets back immediately, with the reason. The library asks two times
    /// for each goal: first if the arm accepts it, and then what to do with it.
    std::map<rclcpp_action::GoalUUID, Failure> refusals_;
    // The library calls the server only while this pointer has it.
    std::shared_ptr<void> server_;
};

} // namespace estafet::arm
