#include "washes.hpp"

#include <estafet/failure.hpp>
#include <estafet/log.hpp>
#include <estafet/run_clock.hpp>

#include <algorithm>
#include <chrono>
#include <expected>
#include <format>
#include <mutex>
#include <stop_token>
#include <string>
#include <thread>
#include <utility>

namespace estafet::wash {

Washes::Washes(RunClock& clock, PartPlace& place, Durations durations, OnChange on_change, Log& log)
    : clock_{clock}, place_{place}, durations_{std::move(durations)},
      on_change_{std::move(on_change)}, log_{log} {}

Result<void> Washes::start(const WashOrder& order) {
    Result<void> decision = decide(order);
    if (!decision) {
        log_.warning(
            std::format("The wash cannot decide about the order now: {}", decision.error().reason),
            LogOrder{.part = "", .number = order.number});
    }
    return decision;
}

Result<void> Washes::decide(const WashOrder& order) {
    if (!needs_part(order)) {
        return {};
    }
    const std::stop_token stop = stop_.get_token();
    const Result<std::string> part = place_.part(stop);
    if (!part) {
        return std::unexpected{part.error()};
    }
    if (part->empty()) {
        refuse(Refusal::no_part);
        return {};
    }
    const Result<double> extra_seconds = place_.start_step(order.number, stop);
    if (!extra_seconds) {
        return std::unexpected{extra_seconds.error()};
    }

    const std::scoped_lock lock{mutex_};
    // The program can stop while the wash looks for the part.
    if (stop.stop_requested()) {
        return std::unexpected{Failure{"The wash program stops."}};
    }
    // The clock stands still until the wash waits for the end of the work.
    ClockHold hold = clock_.hold();
    records_[order.number] = {
        .state = WashState::running,
        .ends_at = clock_.now() + durations_.at(order.program) + *extra_seconds,
    };
    last_ = order.number;
    last_refusal_ = Refusal::none;
    is_active_ = true;
    on_change_(WashState::running);
    thread_ = std::jthread{
        [this, order, part = *part, hold = std::move(hold)](const std::stop_token& ends) mutable {
            work(order, part, std::move(hold), ends);
        }};
    return {};
}

WashStatus Washes::status() const {
    const std::scoped_lock lock{mutex_};
    WashStatus status{.order = last_, .last_refusal = last_refusal_};
    if (const auto record = records_.find(last_); record != records_.end()) {
        status.state = record->second.state;
        if (status.state == WashState::running) {
            status.remaining_seconds = std::max(0.0, record->second.ends_at - clock_.now());
        }
    }
    return status;
}

void Washes::stop(std::chrono::duration<double> limit) {
    stop_.request_stop();
    {
        std::unique_lock lock{mutex_};
        changed_.wait_for(lock, limit, [this] { return !is_active_; });
    }
    thread_.request_stop();
    if (thread_.joinable()) {
        thread_.join();
    }
}

bool Washes::needs_part(const WashOrder& order) {
    const std::scoped_lock lock{mutex_};
    const bool is_known = records_.contains(order.number);
    if (is_active_ && order.number != last_) {
        last_refusal_ = Refusal::busy;
        return false;
    }
    if (!is_known && !durations_.contains(order.program)) {
        last_refusal_ = Refusal::unknown_program;
        return false;
    }
    if (is_known) {
        last_ = order.number;
        last_refusal_ = Refusal::none;
    }
    return !is_known;
}

void Washes::refuse(Refusal reason) {
    const std::scoped_lock lock{mutex_};
    last_refusal_ = reason;
}

void Washes::work(const WashOrder& order, const std::string& part, ClockHold hold,
                  const std::stop_token& stop) {
    const LogOrder fields{.part = part, .number = order.number};
    log_.info(std::format("The wash program {} starts.", order.program), fields);
    double ends_at = 0;
    {
        const std::scoped_lock lock{mutex_};
        ends_at = records_.at(order.number).ends_at;
    }
    const Result<void> ended = wait_for_end(hold, ends_at, stop);
    const WashState end = ended ? WashState::done : WashState::failed;
    // The log line comes first, so that it is there when somebody sees the end.
    log_.info(ended ? "The part is clean." : ended.error().reason, fields);
    {
        const std::scoped_lock lock{mutex_};
        records_.at(order.number).state = end;
        is_active_ = false;
        on_change_(end);
    }
    changed_.notify_all();
}

Result<void> Washes::wait_for_end(ClockHold& hold, double ends_at, const std::stop_token& stop) {
    double seconds = ends_at - clock_.now();
    while (hold.sleep(seconds, stop)) {
        // The remaining time stays 0 during a delay, because the wash does not know the new end.
        const Result<double> delay = place_.delay_seconds(stop);
        if (!delay) {
            return std::unexpected{delay.error()};
        }
        if (*delay <= 0) {
            return {};
        }
        seconds = *delay;
    }
    return std::unexpected{Failure{"The wash program stopped before the end."}};
}

} // namespace estafet::wash
