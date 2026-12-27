#include "run_clock.hpp"

#include <algorithm>
#include <mutex>
#include <stop_token>
#include <utility>

namespace estafet::arm {

double RunClock::now() const {
    const std::scoped_lock lock{mutex_};
    return now_;
}

void RunClock::advance_to(double time) {
    {
        const std::scoped_lock lock{mutex_};
        now_ = std::max(now_, time);
        for (Waiter& waiter : waiters_) {
            if (waiter.is_awake || waiter.time > now_) {
                continue;
            }
            waiter.is_awake = true;
            if (waiter.takes_hold) {
                start_work();
            }
        }
    }
    changed_.notify_all();
}

bool RunClock::wait_until(double time, const std::stop_token& stop) {
    return wait(time, false, stop);
}

ClockHold RunClock::hold() { return ClockHold{*this}; }

bool RunClock::wait_until_idle(const std::stop_token& stop) {
    std::unique_lock lock{mutex_};
    return changed_.wait(lock, stop, [this] { return holds_ == 0; });
}

bool RunClock::take_worked() {
    const std::scoped_lock lock{mutex_};
    return std::exchange(worked_, false);
}

bool RunClock::wait(double time, bool takes_hold, const std::stop_token& stop) {
    std::unique_lock lock{mutex_};
    if (time <= now_) {
        return true;
    }
    const auto waiter = waiters_.insert(waiters_.end(), {.time = time, .takes_hold = takes_hold});
    if (takes_hold) {
        end_work();
        changed_.notify_all();
    }
    const bool is_awake = changed_.wait(lock, stop, [&] { return waiter->is_awake; });
    waiters_.erase(waiter);
    if (takes_hold && !is_awake) {
        start_work();
    }
    return is_awake;
}

void RunClock::start_work() {
    ++holds_;
    worked_ = true;
}

void RunClock::end_work() { --holds_; }

ClockHold::ClockHold(RunClock& clock) : clock_{&clock} {
    const std::scoped_lock lock{clock.mutex_};
    clock.start_work();
}

ClockHold::ClockHold(ClockHold&& other) noexcept
    : clock_{other.clock_}, holds_{std::exchange(other.holds_, false)} {}

ClockHold::~ClockHold() {
    if (holds_) {
        {
            const std::scoped_lock lock{clock_->mutex_};
            clock_->end_work();
        }
        clock_->changed_.notify_all();
    }
}

bool ClockHold::sleep(double seconds, const std::stop_token& stop) {
    return clock_->wait(clock_->now() + seconds, true, stop);
}

} // namespace estafet::arm
