#pragma once

#include "mover.hpp"
#include "orders.hpp"

#include <rclcpp/node.hpp>

#include <memory>

/// The API of the arm for the scheduler. See api/arm-ros2/README.md.
namespace estafet::arm {

/// Serves the action `move_part` in the namespace of a node.
class ActionServer {
  public:
    /// The orders and the places must live longer than the executor of the node.
    ActionServer(const std::shared_ptr<rclcpp::Node>& node, Orders& orders, const Places& places);

  private:
    // The library calls the server only while this pointer has it.
    std::shared_ptr<void> server_;
};

} // namespace estafet::arm
