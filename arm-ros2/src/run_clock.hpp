#pragma once

#include <condition_variable>
#include <list>
#include <mutex>
#include <stop_token>

namespace estafet::arm {

class ClockHold;

/// The time of the run in seconds. All parts of the program wait on this clock, and not on the
/// clock of the computer. One thread moves it, and all other threads can wait on it.
class RunClock {
  public:
    RunClock() = default;
    RunClock(const RunClock&) = delete;
    RunClock(RunClock&&) = delete;
    RunClock& operator=(const RunClock&) = delete;
    RunClock& operator=(RunClock&&) = delete;
    ~RunClock() = default;

    [[nodiscard]] double now() const;

    /// Moves the clock, and wakes everybody who waits for this time. It never goes back.
    void advance_to(double time);

    /// Waits until the clock shows this time or a later one. Returns false after a stop.
    [[nodiscard]] bool wait_until(double time, const std::stop_token& stop);

    /// Says that there is work which must end before the clock moves again. Only a clock that waits
    /// for its programs obeys this. The clock of the 3D world goes on.
    [[nodiscard]] ClockHold hold();

    /// Waits until no work holds the clock. Returns false after a stop.
    [[nodiscard]] bool wait_until_idle(const std::stop_token& stop);

    /// Tells if there was work since the last call of this function.
    [[nodiscard]] bool take_worked();

  private:
    friend class ClockHold;

    struct Waiter {
        double time{};
        // The clock takes the hold again before anybody can see that it is idle.
        bool takes_hold{};
        bool is_awake{};
    };

    [[nodiscard]] bool wait(double time, bool takes_hold, const std::stop_token& stop);
    void start_work();
    void end_work();

    mutable std::mutex mutex_;
    std::condition_variable_any changed_;
    std::list<Waiter> waiters_;
    double now_{};
    int holds_{};
    bool worked_{};
};

/// Work that holds the clock, except while it waits for a later time. The clock must live longer.
class ClockHold {
  public:
    explicit ClockHold(RunClock& clock);
    ClockHold(const ClockHold&) = delete;
    ClockHold(ClockHold&& other) noexcept;
    ClockHold& operator=(const ClockHold&) = delete;
    ClockHold& operator=(ClockHold&&) = delete;
    ~ClockHold();

    /// Waits for a time from now. The clock can move during this time. Returns false after a stop.
    [[nodiscard]] bool sleep(double seconds, const std::stop_token& stop);

  private:
    RunClock* clock_;
    bool holds_{true};
};

} // namespace estafet::arm
