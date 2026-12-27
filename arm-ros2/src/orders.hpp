#pragma once

#include "failure.hpp"
#include "run_clock.hpp"

#include <chrono>
#include <condition_variable>
#include <cstdint>
#include <functional>
#include <map>
#include <mutex>
#include <optional>
#include <stop_token>
#include <string>
#include <thread>
#include <vector>

namespace estafet::arm {

/// Move a part from one place to another.
struct MoveOrder {
    int number{};
    std::string part;
    std::string origin;
    std::string target;
};

/// What the arm does.
enum class Phase : std::uint8_t { pick, carry, place, go_back };

/// How an order ended.
struct MoveEnd {
    /// It is empty when the arm moved the part.
    std::optional<Failure> failure;
    double accepted_at{};
    double ended_at{};

    bool operator==(const MoveEnd&) const = default;
};

/// Somebody who follows an order. The calls come from the thread that does the order, and they must
/// not wait.
struct Follower {
    std::function<void(Phase phase, int picks)> on_phase;
    /// The last call.
    std::function<void(const MoveEnd& end)> on_end;
};

/// How many states of an order the scheduler gets: one when it runs, and one when it ended. The
/// phases do not count, because one of them can be missing.
struct OrderReports {
    int number{};
    int count{};

    bool operator==(const OrderReports&) const = default;
};

/// Accepts one order at a time, and remembers all orders of the run.
class Orders {
  public:
    using Progress = std::function<void(Phase phase, int picks)>;
    /// Does one order. The hold is for the full work.
    using Work = std::function<Result<void>(const MoveOrder& order, const Progress& progress,
                                            ClockHold& hold, const std::stop_token& stop)>;
    /// Gets a text about an order for the log.
    using Log = std::function<void(const MoveOrder& order, const std::string& text)>;

    Orders(RunClock& clock, Work work, Log log);
    Orders(const Orders&) = delete;
    Orders(Orders&&) = delete;
    Orders& operator=(const Orders&) = delete;
    Orders& operator=(Orders&&) = delete;
    ~Orders() = default;

    /// Accepts an order. A known number does not start the work again. The clock of the run stands
    /// still from this call until the order waits for a later time.
    [[nodiscard]] Result<void> submit(const MoveOrder& order);

    /// Tells the follower each change of an accepted order from now on. An order that ended gives
    /// only its end.
    void follow(int number, Follower follower);

    /// Returns the number of reports of the last order, or nothing without a change. The arm does
    /// one order at a time, so an earlier order has no new reports.
    [[nodiscard]] std::optional<OrderReports> take_new_reports();

    /// Accepts no more orders, and waits for the active one, so that no order stays open. After
    /// this real time, the active order is failed.
    void stop(std::chrono::duration<double> limit);

  private:
    struct Record {
        MoveOrder order;
        double accepted_at{};
        std::optional<MoveEnd> end;
        std::vector<Follower> followers;
    };

    void run(const std::stop_token& stop);
    void do_order(Record& record, ClockHold hold, const std::stop_token& stop);

    RunClock& clock_;
    Work work_;
    Log log_;
    std::mutex mutex_;
    std::condition_variable_any changed_;
    // A map does not move its records.
    std::map<int, Record> records_;
    Record* active_{};
    // It is empty when the thread has the active order.
    std::optional<ClockHold> next_hold_;
    int last_number_{};
    std::optional<OrderReports> known_reports_;
    bool stops_{};
    // The last member, so that the thread stops before the others go away.
    std::jthread thread_;
};

} // namespace estafet::arm
