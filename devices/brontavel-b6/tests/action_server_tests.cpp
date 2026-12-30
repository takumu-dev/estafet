#include "action_server.hpp"

#include "fakes.hpp"
#include "mover.hpp"
#include "orders.hpp"
#include "planned_mover.hpp"
#include <estafet/failure.hpp>
#include <estafet/run_clock.hpp>

#include <action_msgs/srv/cancel_goal.hpp>
#include <catch2/catch_test_macros.hpp>
#include <catch2/generators/catch_generators.hpp>
#include <estafet_arm_interfaces/action/move_part.hpp>
#include <rclcpp/executors/single_threaded_executor.hpp>
#include <rclcpp/node.hpp>
#include <rclcpp/utilities.hpp>
#include <rclcpp_action/client.hpp>
#include <rclcpp_action/client_goal_handle.hpp>
#include <rclcpp_action/create_client.hpp>

#include <chrono>
#include <future>
#include <memory>
#include <mutex>
#include <stop_token>
#include <string>
#include <thread>
#include <utility>
#include <vector>

// The arm obeys api/arm-ros2/README.md and the rules that are the same for all devices.
namespace estafet::arm {
namespace {

using estafet_arm_interfaces::action::MovePart;
using Client = rclcpp_action::Client<MovePart>;
using GoalHandle = rclcpp_action::ClientGoalHandle<MovePart>;

constexpr std::chrono::seconds patience{10};

/// Returns the value of a future, or fails the test.
template <typename T> T get(const std::shared_future<T>& future) {
    REQUIRE(future.wait_for(patience) == std::future_status::ready);
    return future.get();
}

MovePart::Goal goal(int number, std::string origin = "waiting-1", std::string target = "cnc-1") {
    MovePart::Goal goal;
    goal.order = number;
    goal.part = "B1";
    goal.from_place = std::move(origin);
    goal.to_place = std::move(target);
    return goal;
}

/// ROS 2 in this process. Its messages stay on this computer.
class Ros {
  public:
    Ros() { rclcpp::init(0, nullptr); }

    Ros(const Ros&) = delete;
    Ros(Ros&&) = delete;
    Ros& operator=(const Ros&) = delete;
    Ros& operator=(Ros&&) = delete;

    ~Ros() { rclcpp::shutdown(); }
};

/// The action of an arm, and a client of it on a real connection.
struct Arm {
    explicit Arm(Orders::Work work)
        : orders{clock, std::move(work), [](const MoveOrder&, const std::string&) {}} {
        clock.advance_to(100.0);
        executor.add_node(server_node);
        client_executor.add_node(client_node);
        spinning = std::jthread{[this] { executor.spin(); }};
        client_spinning = std::jthread{[this] { client_executor.spin(); }};
        REQUIRE(action_client->wait_for_action_server(patience));
    }

    Arm(const Arm&) = delete;
    Arm(Arm&&) = delete;
    Arm& operator=(const Arm&) = delete;
    Arm& operator=(Arm&&) = delete;

    ~Arm() {
        orders.stop(std::chrono::seconds{0});
        client_executor.cancel();
        executor.cancel();
    }

    /// Sends a goal. The arm accepts each goal.
    std::shared_future<GoalHandle::WrappedResult> send(const MovePart::Goal& goal) {
        Client::SendGoalOptions options;
        options.feedback_callback = [this](const GoalHandle::SharedPtr&,
                                           const std::shared_ptr<const MovePart::Feedback>& now) {
            const std::scoped_lock lock{seen_mutex};
            seen.push_back(now->phase);
        };
        last_goal = get(action_client->async_send_goal(goal, options));
        REQUIRE(last_goal);
        return action_client->async_get_result(last_goal);
    }

    /// Asks the arm to stop the last order. Returns true when the arm agrees.
    bool cancel() {
        return get(action_client->async_cancel_goal(last_goal))->return_code ==
               action_msgs::srv::CancelGoal::Response::ERROR_NONE;
    }

    [[nodiscard]] std::vector<int> phases() const {
        const std::scoped_lock lock{seen_mutex};
        return seen;
    }

    RunClock clock;
    Orders orders;
    GoalHandle::SharedPtr last_goal;
    Ros ros;
    std::shared_ptr<rclcpp::Node> server_node{std::make_shared<rclcpp::Node>("arm", "/arm_1")};
    std::shared_ptr<rclcpp::Node> client_node{std::make_shared<rclcpp::Node>("scheduler")};
    Places places{testing::places()};
    ActionServer action_server{server_node, orders, places};
    Client::SharedPtr action_client{
        rclcpp_action::create_client<MovePart>(client_node, "/arm_1/move_part"),
    };
    rclcpp::executors::SingleThreadedExecutor executor;
    // As in the factory, the client does not wait for the thread of the arm.
    rclcpp::executors::SingleThreadedExecutor client_executor;
    mutable std::mutex seen_mutex;
    std::vector<int> seen;
    std::jthread spinning;
    std::jthread client_spinning;
};

/// The arm of the calculated world. Each move needs 17 seconds.
struct PlannedArm {
    testing::FakePlaces places;
    PlannedMover mover{places, 17.0};
    Arm arm{[this](const MoveOrder& order, const Orders::Progress&, ClockHold& hold,
                   const std::stop_token& stop) { return mover.move(order, hold, stop); }};

    void end_order() {
        REQUIRE(arm.clock.wait_until_idle({}));
        arm.clock.advance_to(117.0);
    }
};

void check_refusal(const GoalHandle::WrappedResult& result, const std::string& reason) {
    CHECK(result.code == rclcpp_action::ResultCode::SUCCEEDED);
    CHECK(result.result->failure == reason);
}

TEST_CASE("an order ends with its times on the clock of the run", "[action]") {
    PlannedArm planned;

    const auto result = planned.arm.send(goal(7));
    planned.end_order();

    CHECK(get(result).code == rclcpp_action::ResultCode::SUCCEEDED);
    CHECK(result.get().result->failure.empty());
    CHECK(result.get().result->accepted_at == 100.0);
    CHECK(result.get().result->ended_at == 117.0);
}

TEST_CASE("the arm has the order before the client gets the answer", "[action]") {
    Arm arm{[](const MoveOrder&, const Orders::Progress&, ClockHold&,
               const std::stop_token&) -> Result<void> { return {}; }};

    // The clock of a fast run moves when nobody has work, and then the order would start too late.
    for (int number = 1; number <= 50; ++number) {
        const auto result = arm.send(goal(number));
        REQUIRE(arm.orders.take_new_reports().value_or(OrderReports{}).number == number);
        get(result);
    }
}

TEST_CASE("an order that fails gives the reason", "[action]") {
    PlannedArm planned;

    check_refusal(get(planned.arm.send(goal(7, "waiting-2"))),
                  "The part B1 is not in the place waiting-2.");
}

TEST_CASE("the same order number does not do the work again", "[action]") {
    PlannedArm planned;

    const auto first = planned.arm.send(goal(7));
    const auto second = planned.arm.send(goal(7));
    planned.end_order();
    CHECK(get(first).code == rclcpp_action::ResultCode::SUCCEEDED);
    CHECK(get(second).code == rclcpp_action::ResultCode::SUCCEEDED);

    planned.arm.clock.advance_to(200.0);
    const auto third = get(planned.arm.send(goal(7)));
    CHECK(third.code == rclcpp_action::ResultCode::SUCCEEDED);
    CHECK(third.result->ended_at == 117.0);
}

TEST_CASE("the arm refuses a second order while it is busy", "[action]") {
    PlannedArm planned;
    const auto first = planned.arm.send(goal(7));

    check_refusal(get(planned.arm.send(goal(8))), "The arm is busy with the order 7.");

    planned.end_order();
    CHECK(get(first).code == rclcpp_action::ResultCode::SUCCEEDED);
}

TEST_CASE("the arm refuses an order that is not valid", "[action]") {
    const auto [order, reason] = GENERATE(table<MovePart::Goal, std::string>({
        {goal(0), "The order number is not positive."},
        {goal(7, "moon"), "The place 'moon' is unknown."},
        {goal(7, "waiting-1", "moon"), "The place 'moon' is unknown."},
    }));
    PlannedArm planned;

    check_refusal(get(planned.arm.send(order)), reason);
}

TEST_CASE("nobody can cancel an order", "[action]") {
    PlannedArm planned;
    const auto result = planned.arm.send(goal(7));

    CHECK_FALSE(planned.arm.cancel());

    planned.end_order();
    CHECK(get(result).code == rclcpp_action::ResultCode::SUCCEEDED);
}

TEST_CASE("the active order is failed when the program stops", "[action]") {
    PlannedArm planned;
    const auto result = planned.arm.send(goal(7));

    planned.arm.orders.stop(std::chrono::milliseconds{10});

    check_refusal(get(result), "The arm program stopped.");
}

TEST_CASE("the arm says what it does", "[action]") {
    std::promise<void> free;
    Arm arm{[&free](const MoveOrder&, const Orders::Progress& progress, ClockHold&,
                    const std::stop_token&) -> Result<void> {
        // The client must be ready for the feedback.
        free.get_future().wait();
        for (const Phase phase : {Phase::pick, Phase::carry, Phase::place, Phase::go_back}) {
            progress(phase, 1);
        }
        return {};
    }};
    const auto result = arm.send(goal(7));
    // The answer to the goal can come before the arm knows the client. The arm has one thread for
    // its requests, so it knows the client when it answers the next request.
    CHECK_FALSE(arm.cancel());

    free.set_value();
    get(result);

    const auto limit = std::chrono::steady_clock::now() + patience;
    while (arm.phases().size() < 4 && std::chrono::steady_clock::now() < limit) {
        std::this_thread::sleep_for(std::chrono::milliseconds{1});
    }
    CHECK(arm.phases() == std::vector<int>{1, 2, 3, 4});
}

} // namespace
} // namespace estafet::arm
