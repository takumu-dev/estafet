#pragma once

#include "washes.hpp"
#include <estafet/failure.hpp>
#include <estafet/log.hpp>
#include <estafet/run_clock.hpp>

#include <chrono>
#include <expected>
#include <functional>
#include <mutex>
#include <sstream>
#include <stop_token>
#include <string>
#include <thread>
#include <vector>

namespace estafet::wash::testing {

/// The place in the wash, with a part that a test can take away.
struct FakePlace final : PartPlace {
    Result<std::string> part(const std::stop_token& /*stop*/) override {
        on_question();
        if (is_away) {
            return std::unexpected{Failure{"The world is away."}};
        }
        return part_name;
    }

    Result<double> start_step(int order, const std::stop_token& /*stop*/) override {
        started.push_back(order);
        if (is_away_for_start) {
            return std::unexpected{Failure{"The world is away."}};
        }
        return extra_seconds;
    }

    Result<double> delay_seconds(const std::stop_token& /*stop*/) override {
        if (delays.empty()) {
            return 0.0;
        }
        const Result<double> next = delays.front();
        delays.erase(delays.begin());
        return next;
    }

    std::string part_name{"A1"};
    /// The answers for the end of the work. After them, the work can end.
    std::vector<Result<double>> delays;
    double extra_seconds{};
    bool is_away{};
    bool is_away_for_start{};
    std::function<void()> on_question{[] {}};
    std::vector<int> started;
};

/// A wash with the programs 1 (360 seconds) and 4 (180 seconds). The run starts at 100 seconds.
struct TestWash {
    TestWash() { clock.advance_to(100.0); }

    /// Moves the clock to the end of the active order, and waits until the wash knows it.
    void end_order_at(double time) {
        // The clock of a fast run also waits before each step.
        static_cast<void>(clock.wait_until_idle({}));
        clock.advance_to(time);
        static_cast<void>(clock.wait_until_idle({}));
    }

    [[nodiscard]] std::vector<WashState> states() {
        const std::scoped_lock lock{mutex};
        return seen;
    }

    RunClock clock;
    FakePlace place;
    std::ostringstream output;
    Log log{output, "wash-1", "run-1"};
    std::mutex mutex;
    std::vector<WashState> seen;
    Washes washes{clock,
                  place,
                  {{1, 360.0}, {4, 180.0}},
                  [this](WashState state) {
                      const std::scoped_lock lock{mutex};
                      seen.push_back(state);
                  },
                  log};
};

} // namespace estafet::wash::testing
