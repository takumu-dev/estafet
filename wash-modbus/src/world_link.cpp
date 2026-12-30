#include "world_link.hpp"

#include "washes.hpp"
#include <estafet/failure.hpp>
#include <estafet/log.hpp>
#include <estafet/world.grpc.pb.h>
#include <estafet/world.pb.h>
#include <estafet/world_request.hpp>

#include <grpcpp/client_context.h>
#include <grpcpp/support/status.h>
#include <grpcpp/support/sync_stream.h>

#include <chrono>
#include <format>
#include <memory>
#include <mutex>
#include <stop_token>
#include <string>
#include <utility>

namespace estafet::wash {
namespace {

// The time between two tries to connect, in real time.
constexpr std::chrono::milliseconds retry_pause{1000};

[[nodiscard]] world::v1::MachineState machine_state(WashState state) {
    switch (state) {
    case WashState::running:
        return world::v1::MACHINE_STATE_WORKS;
    case WashState::failed:
        return world::v1::MACHINE_STATE_ERROR;
    case WashState::ready:
    case WashState::done:
        break;
    }
    return world::v1::MACHINE_STATE_WAITS;
}

} // namespace

GrpcPartPlace::GrpcPartPlace(const std::shared_ptr<grpc::Channel>& channel, std::string machine,
                             std::chrono::duration<double> limit)
    : stub_{world::v1::WorldLink::NewStub(channel)}, machine_{std::move(machine)}, limit_{limit} {}

Result<std::string> GrpcPartPlace::part(const std::stop_token& stop) {
    world::v1::GetPlaceRequest request;
    // The place in a machine has the name of the machine.
    request.set_place(machine_);
    return ask_world(*stub_, &world::v1::WorldLink::Stub::GetPlace, request, limit_, stop)
        .transform([](const world::v1::GetPlaceResponse& response) { return response.part(); });
}

Result<double> GrpcPartPlace::start_step(int order, const std::stop_token& stop) {
    world::v1::StartProcessRequest request;
    request.set_machine(machine_);
    request.set_order(order);
    // Only an inspection finds that a part is not good, so the other field has no meaning.
    return ask_world(*stub_, &world::v1::WorldLink::Stub::StartProcess, request, limit_, stop)
        .transform([](const world::v1::StartProcessResponse& response) {
            return response.extra_seconds();
        });
}

Result<double> GrpcPartPlace::delay_seconds(const std::stop_token& stop) {
    world::v1::GetDelayRequest request;
    request.set_device(machine_);
    return ask_world(*stub_, &world::v1::WorldLink::Stub::GetDelay, request, limit_, stop)
        .transform([](const world::v1::GetDelayResponse& response) { return response.seconds(); });
}

StateDisplay::StateDisplay(const std::shared_ptr<grpc::Channel>& channel, std::string machine,
                           Log& log, std::chrono::milliseconds repeat)
    : stub_{world::v1::WorldLink::NewStub(channel)}, machine_{std::move(machine)}, log_{log},
      repeat_{repeat}, thread_{[this](const std::stop_token& stop) { run(stop); }} {}

void StateDisplay::show(WashState state) {
    {
        const std::scoped_lock lock{mutex_};
        state_ = state;
        is_new_ = true;
    }
    changed_.notify_all();
}

void StateDisplay::run(const std::stop_token& stop) {
    while (!stop.stop_requested()) {
        grpc::ClientContext context;
        context.set_wait_for_ready(true);
        const std::stop_callback cancel{stop, [&context] { context.TryCancel(); }};
        world::v1::ShowMachineStateResponse response;
        const auto call = stub_->ShowMachineState(&context, &response);
        send_states(*call, stop);
        const grpc::Status status = call->Finish();
        if (!stop.stop_requested()) {
            log_.warning(std::format("The wash cannot show its state: {}", status.error_message()));
            std::unique_lock lock{mutex_};
            changed_.wait_for(lock, stop, retry_pause, [] { return false; });
        }
    }
}

void StateDisplay::send_states(grpc::ClientWriter<world::v1::ShowMachineStateRequest>& call,
                               const std::stop_token& stop) {
    world::v1::ShowMachineStateRequest request;
    request.set_machine(machine_);
    std::unique_lock lock{mutex_};
    while (!stop.stop_requested()) {
        is_new_ = false;
        request.set_state(machine_state(state_));
        // The wash can change its state while the world program is slow.
        lock.unlock();
        if (!call.Write(request)) {
            return;
        }
        lock.lock();
        changed_.wait_for(lock, stop, repeat_, [this] { return is_new_; });
    }
}

} // namespace estafet::wash
