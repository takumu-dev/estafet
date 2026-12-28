#include <estafet/clock_link.hpp>

#include <estafet/clock.grpc.pb.h>
#include <estafet/clock.pb.h>
#include <estafet/log.hpp>
#include <estafet/order_reports.hpp>
#include <estafet/run_clock.hpp>

#include <grpc/grpc.h>
#include <grpcpp/client_context.h>
#include <grpcpp/create_channel.h>
#include <grpcpp/security/credentials.h>
#include <grpcpp/support/channel_arguments.h>
#include <grpcpp/support/status.h>

#include <chrono>
#include <condition_variable>
#include <format>
#include <functional>
#include <memory>
#include <mutex>
#include <optional>
#include <stop_token>
#include <string>

namespace estafet {
namespace {

// The time between two tries to connect, in real time.
constexpr std::chrono::milliseconds retry_pause{1000};

/// Waits in real time. A stop ends the wait.
void pause(std::chrono::milliseconds time, const std::stop_token& stop) {
    std::mutex mutex;
    std::unique_lock lock{mutex};
    std::condition_variable_any{}.wait_for(lock, stop, time, [] { return false; });
}

} // namespace

std::shared_ptr<grpc::Channel> open_channel(const std::string& address) {
    grpc::ChannelArguments arguments;
    arguments.SetInt(GRPC_ARG_INITIAL_RECONNECT_BACKOFF_MS, static_cast<int>(retry_pause.count()));
    arguments.SetInt(GRPC_ARG_MAX_RECONNECT_BACKOFF_MS, static_cast<int>(retry_pause.count()));
    return grpc::CreateCustomChannel(address, grpc::InsecureChannelCredentials(), arguments);
}

void follow_clock(const std::shared_ptr<grpc::Channel>& channel, const std::string& program,
                  RunClock& clock,
                  const std::function<std::optional<OrderReports>()>& take_new_reports, Log& log,
                  const std::stop_token& stop) {
    const auto stub = clock::v1::Clock::NewStub(channel);
    // What the world must know. After a lost connection, the world asks for the same time again.
    clock::v1::Confirmation confirmation;
    while (!stop.stop_requested()) {
        grpc::ClientContext context;
        context.set_wait_for_ready(true);
        const std::stop_callback cancel{stop, [&context] { context.TryCancel(); }};
        const auto call = stub->Follow(&context);
        clock::v1::FollowRequest join;
        join.mutable_join()->set_program(program);
        bool is_open = call->Write(join);
        bool is_confirmed = false;
        clock::v1::FollowResponse message;
        while (is_open && call->Read(&message)) {
            if (is_confirmed) {
                // The world continues, so it has the confirmation.
                confirmation.Clear();
            }
            clock.advance_to(message.time());
            is_confirmed = message.must_confirm();
            if (!is_confirmed) {
                continue;
            }
            if (!clock.wait_until_idle(stop)) {
                break;
            }
            confirmation.set_worked(clock.take_worked() || confirmation.worked());
            if (const auto reports = take_new_reports()) {
                auto* const entry = confirmation.add_reports();
                entry->set_order(reports->number);
                entry->set_count(reports->count);
            }
            clock::v1::FollowRequest answer;
            *answer.mutable_confirmation() = confirmation;
            is_open = call->Write(answer);
        }
        const grpc::Status status = call->Finish();
        if (!stop.stop_requested()) {
            log.warning(std::format("No connection to the clock: {}", status.error_message()));
            pause(retry_pause, stop);
        }
    }
}

} // namespace estafet
