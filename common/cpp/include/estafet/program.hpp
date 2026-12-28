#pragma once

#include <signal.h> // NOLINT(modernize-deprecated-headers): <csignal> has no names of POSIX.

#include <stop_token>
#include <thread>

/// The start and the stop of a program.
namespace estafet {

/// A program makes this file when it is ready, and the Compose file tells Docker to look for it. It
/// is in a private folder of the container.
inline constexpr const char* ready_file = "/tmp/ready";

/// Waits for a signal of the user or of Docker, and then requests the stop. Make it before all
/// other threads: they take over its mask, so that only this object receives the signals.
class StopSignal {
  public:
    StopSignal();
    StopSignal(const StopSignal&) = delete;
    StopSignal(StopSignal&&) = delete;
    StopSignal& operator=(const StopSignal&) = delete;
    StopSignal& operator=(StopSignal&&) = delete;
    ~StopSignal();

    [[nodiscard]] std::stop_token token() const { return source_.get_token(); }

  private:
    sigset_t signals_{};
    std::stop_source source_;
    std::jthread thread_;
};

} // namespace estafet
