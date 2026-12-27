#include "action_server.hpp"
#include "clock_link.hpp"
#include "failure.hpp"
#include "log.hpp"
#include "mover.hpp"
#include "options.hpp"
#include "orders.hpp"
#include "planned_mover.hpp"
#include "run_clock.hpp"
#include "run_file.hpp"
#include "world_link.hpp"

#include <rclcpp/executors/single_threaded_executor.hpp>
#include <rclcpp/node.hpp>
#include <rclcpp/utilities.hpp>
#include <signal.h> // NOLINT(modernize-deprecated-headers): <csignal> has no names of POSIX.
#include <unistd.h>

#include <array>
#include <chrono>
#include <cstdlib>
#include <exception>
#include <fstream>
#include <future>
#include <iostream>
#include <limits>
#include <memory>
#include <optional>
#include <span>
#include <stop_token>
#include <string>
#include <thread>
#include <vector>

// Starts the program of one arm.
namespace estafet::arm {
namespace {

// The Compose file tells Docker to look for this file. It is in a private folder of the container.
constexpr const char* ready_file = "/tmp/ready";
// How long the active order can continue after the stop, in real time. A movement needs less time,
// so the arm does not stop with a part in the air.
constexpr std::chrono::seconds order_limit{30};

/// Waits for a signal of the user or of Docker, and then requests the stop. Make it before all
/// other threads: they take over its mask, so that only this object receives the signals.
class StopSignal {
  public:
    StopSignal() {
        sigemptyset(&signals_);
        sigaddset(&signals_, SIGINT);
        sigaddset(&signals_, SIGTERM);
        pthread_sigmask(SIG_BLOCK, &signals_, nullptr);
        thread_ = std::jthread{[this] {
            int signal = 0;
            sigwait(&signals_, &signal);
            source_.request_stop();
        }};
    }

    StopSignal(const StopSignal&) = delete;
    StopSignal(StopSignal&&) = delete;
    StopSignal& operator=(const StopSignal&) = delete;
    StopSignal& operator=(StopSignal&&) = delete;

    ~StopSignal() {
        // The thread still waits when the program ends without a signal.
        kill(getpid(), SIGTERM);
    }

    [[nodiscard]] std::stop_token token() const { return source_.get_token(); }

  private:
    sigset_t signals_{};
    std::stop_source source_;
    std::jthread thread_;
};

/// Starts ROS 2 without its own handling of signals and without its log files.
class RosContext {
  public:
    RosContext() {
        const std::array arguments{"estafet-arm-ros2", "--ros-args", "--disable-external-lib-logs"};
        rclcpp::init(static_cast<int>(arguments.size()), arguments.data(), rclcpp::InitOptions{},
                     rclcpp::SignalHandlerOptions::None);
    }

    RosContext(const RosContext&) = delete;
    RosContext(RosContext&&) = delete;
    RosContext& operator=(const RosContext&) = delete;
    RosContext& operator=(RosContext&&) = delete;

    ~RosContext() { rclcpp::shutdown(); }
};

void serve(const ArmRun& run, const Options& options, Log& log) {
    const StopSignal stop;
    RunClock clock;
    const auto link_channel = open_channel(options.link_address);
    GrpcWorldLink world{link_channel, run.arm.name};
    GrpcPlacesLink places{link_channel};
    Mover mover{run.arm, run.places, world};
    PlannedMover planned_mover{places, run.planned_arm_move};
    Orders orders{clock,
                  [&](const MoveOrder& order, const Orders::Progress& progress, ClockHold& hold,
                      const std::stop_token& order_stop) {
                      return options.planned_moves ? planned_mover.move(order, hold, order_stop)
                                                   : mover.move(order, progress, hold, order_stop);
                  },
                  [&log](const MoveOrder& order, const std::string& text) {
                      log.info(text, LogOrder{.part = order.part, .number = order.number});
                  }};
    const std::jthread following{[&](const std::stop_token& follow_stop) {
        follow_clock(
            open_channel(options.clock_address), run.arm.name, clock,
            [&orders] { return orders.take_new_reports(); }, log, follow_stop);
    }};
    // The time of the run is necessary for the first order.
    if (!clock.wait_until(std::numeric_limits<double>::min(), stop.token())) {
        return;
    }

    const RosContext ros;
    const auto node = std::make_shared<rclcpp::Node>("arm", run.address,
                                                     rclcpp::NodeOptions{}
                                                         .enable_rosout(false)
                                                         .start_parameter_services(false)
                                                         .start_parameter_event_publisher(false));
    const ActionServer server{node, orders, run.places};
    rclcpp::executors::SingleThreadedExecutor executor;
    executor.add_node(node);
    const std::ofstream ready{ready_file};
    log.info("The arm is ready.");
    std::promise<void> stopped;
    const std::stop_callback on_stop{stop.token(), [&] {
                                         // First the last state goes to the scheduler, and then the
                                         // connection closes.
                                         orders.stop(order_limit);
                                         stopped.set_value();
                                         executor.cancel();
                                     }};
    executor.spin_until_future_complete(stopped.get_future());
    log.info("The arm stopped.");
}

int run_program(std::span<char*> arguments) {
    const std::vector<std::string> words{arguments.begin() + 1, arguments.end()};
    const Result<Options> options = parse_options(words);
    if (!options) {
        std::cerr << options.error().reason << '\n';
        return EXIT_FAILURE;
    }
    const Result<ArmRun> run = read_run_file(options->run_file, options->name);
    Log log{std::cerr, options->name, run ? run->run : ""};
    if (!run) {
        log.error(run.error().reason);
        return EXIT_FAILURE;
    }
    try {
        serve(*run, *options, log);
    } catch (const std::exception& error) {
        // The libraries of ROS 2 throw exceptions.
        log.error(error.what());
        return EXIT_FAILURE;
    }
    return EXIT_SUCCESS;
}

} // namespace
} // namespace estafet::arm

int main(int argc, char** argv) {
    return estafet::arm::run_program({argv, static_cast<std::size_t>(argc)});
}
