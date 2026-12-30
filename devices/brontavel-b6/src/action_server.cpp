#include "action_server.hpp"

#include "mover.hpp"
#include "orders.hpp"
#include <estafet/failure.hpp>

#include <estafet_arm_interfaces/action/move_part.hpp>
#include <rclcpp/node.hpp>
#include <rclcpp_action/create_server.hpp>
#include <rclcpp_action/server.hpp>
#include <rclcpp_action/server_goal_handle.hpp>
#include <rclcpp_action/types.hpp>

#include <cstdint>
#include <expected>
#include <format>
#include <memory>
#include <string>
#include <utility>

namespace estafet::arm {
namespace {

using estafet_arm_interfaces::action::MovePart;
using GoalHandle = rclcpp_action::ServerGoalHandle<MovePart>;

std::uint8_t phase_number(Phase phase) {
    switch (phase) {
    case Phase::pick:
        return MovePart::Feedback::PHASE_PICK;
    case Phase::carry:
        return MovePart::Feedback::PHASE_CARRY;
    case Phase::place:
        return MovePart::Feedback::PHASE_PLACE;
    case Phase::go_back:
        return MovePart::Feedback::PHASE_RETURN;
    }
    std::unreachable();
}

/// Ends the goal with the result of its order. A failed order is also a goal that succeeded: some
/// clients get no result of an aborted goal, and then nobody would see the reason.
void finish(GoalHandle& goal, const MoveEnd& end) {
    const auto result = std::make_shared<MovePart::Result>();
    result->failure = end.failure ? end.failure->reason : "";
    result->accepted_at = end.accepted_at;
    result->ended_at = end.ended_at;
    goal.succeed(result);
}

[[nodiscard]] Result<void> check_places(const MovePart::Goal& goal, const Places& places) {
    for (const std::string& place : {goal.from_place, goal.to_place}) {
        if (!places.contains(place)) {
            return std::unexpected{Failure{std::format("The place '{}' is unknown.", place)}};
        }
    }
    return {};
}

[[nodiscard]] Result<void> submit(const MovePart::Goal& goal, Orders& orders,
                                  const Places& places) {
    return check_places(goal, places).and_then([&] {
        return orders.submit({
            .number = goal.order,
            .part = goal.part,
            .origin = goal.from_place,
            .target = goal.to_place,
        });
    });
}

void follow(const std::shared_ptr<GoalHandle>& handle, Orders& orders) {
    orders.follow(handle->get_goal()->order,
                  {
                      .on_phase =
                          [handle](Phase phase, int picks) {
                              const auto feedback = std::make_shared<MovePart::Feedback>();
                              feedback->phase = phase_number(phase);
                              feedback->picks = static_cast<std::uint8_t>(picks);
                              handle->publish_feedback(feedback);
                          },
                      .on_end = [handle](const MoveEnd& end) { finish(*handle, end); },
                  });
}

} // namespace

ActionServer::ActionServer(const std::shared_ptr<rclcpp::Node>& node, Orders& orders,
                           const Places& places)
    : server_{rclcpp_action::create_server<MovePart>(
          node, "move_part",
          // ROS 2 cannot give a reason when it rejects a goal. The arm accepts each goal, and a
          // refused order ends immediately with the reason.
          //
          // The order starts before the client gets the answer. The clock of a fast run could
          // otherwise move between the answer and the start of the order.
          [this, &orders, &places](const rclcpp_action::GoalUUID& id,
                                   const std::shared_ptr<const MovePart::Goal>& goal) {
              if (const Result<void> accepted = submit(*goal, orders, places); !accepted) {
                  refusals_.insert_or_assign(id, accepted.error());
              }
              return rclcpp_action::GoalResponse::ACCEPT_AND_EXECUTE;
          },
          // A client that goes away must not stop the arm with a part in its hand.
          [](const std::shared_ptr<GoalHandle>&) { return rclcpp_action::CancelResponse::REJECT; },
          [this, &orders](const std::shared_ptr<GoalHandle>& handle) {
              if (const auto refusal = refusals_.extract(handle->get_goal_id())) {
                  finish(*handle, {.failure = refusal.mapped()});
              } else {
                  follow(handle, orders);
              }
          })} {}

} // namespace estafet::arm
