#include "modbus_server.hpp"
#include "run_file.hpp"
#include "wash_registers.hpp"
#include "washes.hpp"
#include "world_link.hpp"
#include <estafet/clock_link.hpp>
#include <estafet/failure.hpp>
#include <estafet/log.hpp>
#include <estafet/options.hpp>
#include <estafet/program.hpp>
#include <estafet/run_clock.hpp>
#include <estafet/text_file.hpp>

#include <chrono>
#include <condition_variable>
#include <cstdint>
#include <cstdlib>
#include <exception>
#include <fstream>
#include <iostream>
#include <limits>
#include <mutex>
#include <optional>
#include <span>
#include <stop_token>
#include <string>
#include <thread>
#include <vector>

// Starts the program of one wash machine.
namespace estafet::wash {
namespace {

// The standard port of Modbus TCP. It is open only in Docker.
constexpr std::uint16_t modbus_port = 502;
// How long the active order can continue after the stop, in real time.
constexpr std::chrono::seconds order_limit{30};
// How long an open connection stays after the last order, so that the scheduler gets the last
// state.
constexpr std::chrono::seconds last_state_limit{3};

void wait_for(const std::stop_token& stop) {
    std::mutex mutex;
    std::unique_lock lock{mutex};
    std::condition_variable_any{}.wait(lock, stop, [] { return false; });
}

void serve(const WashRun& run, const Options& options, Log& log) {
    const StopSignal stop;
    RunClock clock;
    const std::jthread following{[&](const std::stop_token& follow_stop) {
        // The scheduler asks for each state, so the clock does not wait for reports of the wash.
        follow_clock(
            open_channel(options.clock_address), options.name, clock, [] { return std::nullopt; },
            log, follow_stop);
    }};
    const auto link_channel = open_channel(options.link_address);
    StateDisplay display{link_channel, options.name, log};
    GrpcPartPlace place{link_channel, options.name};
    Washes washes{clock, place, run.durations, [&](WashState state) { display.show(state); }, log};
    // The time of the run is necessary for the first order.
    if (!clock.wait_until(std::numeric_limits<double>::min(), stop.token())) {
        return;
    }

    WashRegisters registers{washes};
    modbus::Server server{modbus_port, registers};
    const std::ofstream ready{ready_file};
    log.info("The wash is ready.");
    wait_for(stop.token());
    // First the last state goes to the scheduler, and then the connection closes.
    washes.stop(order_limit);
    server.stop(last_state_limit);
    log.info("The wash stopped.");
}

int run_program(std::span<char*> arguments) {
    const std::vector<std::string> words{arguments.begin() + 1, arguments.end()};
    const Result<Options> options = parse_options(words);
    if (!options) {
        std::cerr << options.error().reason << '\n';
        return EXIT_FAILURE;
    }
    const Result<WashRun> run =
        read_text_file(options->run_file).and_then([&](const std::string& text) {
            return parse_run_file(text, options->name);
        });
    Log log{std::cerr, options->name, run ? run->run : ""};
    if (!run) {
        log.error(run.error().reason);
        return EXIT_FAILURE;
    }
    try {
        serve(*run, *options, log);
    } catch (const std::exception& error) {
        // The network library throws an exception when it cannot open the port.
        log.error(error.what());
        return EXIT_FAILURE;
    }
    return EXIT_SUCCESS;
}

} // namespace
} // namespace estafet::wash

int main(int argc, char** argv) {
    return estafet::wash::run_program({argv, static_cast<std::size_t>(argc)});
}
