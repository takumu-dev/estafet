#pragma once

#include <estafet/failure.hpp>
#include <estafet/log.hpp>
#include <estafet/run_clock.hpp>

#include <chrono>
#include <condition_variable>
#include <cstdint>
#include <functional>
#include <map>
#include <mutex>
#include <stop_token>
#include <string>
#include <thread>

namespace estafet::wash {

/// Wash the part in the machine with a program.
struct WashOrder {
    int number{};
    int program{};
};

/// What the wash does. The numbers are the ones of the API.
enum class WashState : std::uint8_t { ready = 0, running = 1, done = 2, failed = 3 };

/// Why the wash refuses an order. The numbers are the ones of the API.
enum class Refusal : std::uint8_t { none = 0, busy = 1, no_part = 2, unknown_program = 3 };

/// All that a client can see of the wash at one time.
struct WashStatus {
    WashState state{WashState::ready};
    double remaining_seconds{};
    /// The active or the last order. It is 0 before the first one.
    int order{};
    /// What happened with the last start.
    Refusal last_refusal{Refusal::none};

    bool operator==(const WashStatus&) const = default;
};

/// The place for a part in the wash.
class PartPlace {
  public:
    PartPlace() = default;
    PartPlace(const PartPlace&) = delete;
    PartPlace(PartPlace&&) = delete;
    PartPlace& operator=(const PartPlace&) = delete;
    PartPlace& operator=(PartPlace&&) = delete;
    virtual ~PartPlace() = default;

    /// Returns the name of the part, or an empty text when there is none.
    [[nodiscard]] virtual Result<std::string> part(const std::stop_token& stop) = 0;

    /// Says that the wash starts to work on its part. Returns how much longer than its program the
    /// work takes, in seconds. The same order again gets the same answer.
    [[nodiscard]] virtual Result<double> start_step(int order, const std::stop_token& stop) = 0;

    /// Returns how many seconds longer the work takes now. It is 0 when the work can end.
    [[nodiscard]] virtual Result<double> delay_seconds(const std::stop_token& stop) = 0;
};

/// Does one order at a time, and remembers all orders of the run.
class Washes {
  public:
    /// The seconds of each program.
    using Durations = std::map<int, double>;
    /// Gets each new state of the wash. It must not wait, and it must not use the wash.
    using OnChange = std::function<void(WashState state)>;

    Washes(RunClock& clock, PartPlace& place, Durations durations, OnChange on_change, Log& log);
    Washes(const Washes&) = delete;
    Washes(Washes&&) = delete;
    Washes& operator=(const Washes&) = delete;
    Washes& operator=(Washes&&) = delete;
    ~Washes() = default;

    /// Decides about an order. After this, `status()` shows the order or the refusal. A known
    /// number does not start the work again. A failure says that no decision is possible now, and
    /// that the same order can come again. Only one thread can call this function.
    [[nodiscard]] Result<void> start(const WashOrder& order);

    [[nodiscard]] WashStatus status() const;

    /// Accepts no more orders, and waits for the active one, so that no order stays open. After
    /// this real time, the active order is failed.
    void stop(std::chrono::duration<double> limit);

  private:
    struct Record {
        WashState state{WashState::running};
        double ends_at{};
    };

    [[nodiscard]] Result<void> decide(const WashOrder& order);
    /// Tells if the order is new and possible. If not, the status shows the decision.
    [[nodiscard]] bool needs_part(const WashOrder& order);
    void refuse(Refusal reason);
    void work(const WashOrder& order, const std::string& part, ClockHold hold,
              const std::stop_token& stop);
    /// Waits until nothing makes the work longer. A failure says why the work cannot end.
    [[nodiscard]] Result<void> wait_for_end(ClockHold& hold, double ends_at,
                                            const std::stop_token& stop);

    RunClock& clock_;
    PartPlace& place_;
    Durations durations_;
    OnChange on_change_;
    Log& log_;
    mutable std::mutex mutex_;
    std::condition_variable changed_;
    std::map<int, Record> records_;
    // The active or the last order.
    int last_{};
    Refusal last_refusal_{Refusal::none};
    bool is_active_{};
    // It ends the questions about the part.
    std::stop_source stop_;
    // The last member, so that the thread stops before the others go away.
    std::jthread thread_;
};

} // namespace estafet::wash
