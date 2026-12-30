#include "orders.hpp"

#include <estafet/failure.hpp>
#include <estafet/order_reports.hpp>
#include <estafet/run_clock.hpp>

#include <chrono>
#include <expected>
#include <format>
#include <mutex>
#include <optional>
#include <stop_token>
#include <utility>
#include <vector>

namespace estafet::arm {

Orders::Orders(RunClock& clock, Work work, Log log)
    : clock_{clock}, work_{std::move(work)}, log_{std::move(log)},
      thread_{[this](const std::stop_token& stop) { run(stop); }} {}

Result<void> Orders::submit(const MoveOrder& order) {
    if (order.number <= 0) {
        return std::unexpected{Failure{"The order number is not positive."}};
    }
    {
        const std::scoped_lock lock{mutex_};
        if (records_.contains(order.number)) {
            return {};
        }
        if (stops_) {
            return std::unexpected{Failure{"The arm program stops."}};
        }
        if (active_ != nullptr) {
            return std::unexpected{
                Failure{std::format("The arm is busy with the order {}.", active_->order.number)}};
        }
        active_ = &records_[order.number];
        active_->order = order;
        active_->accepted_at = clock_.now();
        next_hold_.emplace(clock_.hold());
        last_number_ = order.number;
    }
    changed_.notify_all();
    return {};
}

void Orders::follow(int number, Follower follower) {
    std::optional<MoveEnd> end;
    {
        const std::scoped_lock lock{mutex_};
        const auto record = records_.find(number);
        if (record == records_.end()) {
            return;
        }
        end = record->second.end;
        if (!end) {
            record->second.followers.push_back(std::move(follower));
            return;
        }
    }
    follower.on_end(*end);
}

std::optional<OrderReports> Orders::take_new_reports() {
    const std::scoped_lock lock{mutex_};
    const auto last = records_.find(last_number_);
    if (last == records_.end()) {
        return std::nullopt;
    }
    const OrderReports reports{.number = last_number_, .count = last->second.end ? 2 : 1};
    if (reports == known_reports_) {
        return std::nullopt;
    }
    known_reports_ = reports;
    return reports;
}

void Orders::stop(std::chrono::duration<double> limit) {
    {
        std::unique_lock lock{mutex_};
        stops_ = true;
        changed_.wait_for(lock, limit, [this] { return active_ == nullptr; });
    }
    thread_.request_stop();
    if (thread_.joinable()) {
        thread_.join();
    }
}

void Orders::run(const std::stop_token& stop) {
    while (true) {
        std::unique_lock lock{mutex_};
        changed_.wait(lock, stop, [this] { return next_hold_.has_value(); });
        // An accepted order also ends when the program stops.
        if (!next_hold_) {
            return;
        }
        ClockHold hold{std::move(*next_hold_)};
        next_hold_.reset();
        Record& record = *active_;
        lock.unlock();
        do_order(record, std::move(hold), stop);
    }
}

void Orders::do_order(Record& record, ClockHold hold, const std::stop_token& stop) {
    // The order does not change after its start, so the thread can read it without the lock.
    const MoveOrder& order = record.order;
    log_(order, std::format("Moves the part from {} to {}.", order.origin, order.target));
    const Progress progress = [&](Phase phase, int picks) {
        std::vector<Follower> followers;
        {
            const std::scoped_lock lock{mutex_};
            followers = record.followers;
        }
        for (const Follower& follower : followers) {
            follower.on_phase(phase, picks);
        }
    };
    Result<void> result = work_(order, progress, hold, stop);
    if (!result && stop.stop_requested()) {
        result = std::unexpected{Failure{"The arm program stopped."}};
    }

    MoveEnd end{
        .failure = std::nullopt,
        .accepted_at = record.accepted_at,
        .ended_at = clock_.now(),
    };
    if (!result) {
        end.failure = result.error();
    }
    // The log line comes first, so that it is there when somebody sees the end.
    log_(order, result ? "The order is done." : "The order is failed.");
    std::vector<Follower> followers;
    {
        const std::scoped_lock lock{mutex_};
        record.end = end;
        followers = std::exchange(record.followers, {});
        active_ = nullptr;
    }
    changed_.notify_all();
    for (const Follower& follower : followers) {
        follower.on_end(end);
    }
}

} // namespace estafet::arm
