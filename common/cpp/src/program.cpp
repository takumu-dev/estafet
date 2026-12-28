#include <estafet/program.hpp>

#include <signal.h> // NOLINT(modernize-deprecated-headers): <csignal> has no names of POSIX.
#include <unistd.h>

#include <thread>

namespace estafet {

StopSignal::StopSignal() {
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

StopSignal::~StopSignal() {
    // The thread still waits when the program ends without a signal.
    kill(getpid(), SIGTERM);
}

} // namespace estafet
