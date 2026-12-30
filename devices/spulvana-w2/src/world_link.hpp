#pragma once

#include "washes.hpp"
#include <estafet/failure.hpp>
#include <estafet/log.hpp>
#include <estafet/world.grpc.pb.h>
#include <estafet/world_request.hpp>

#include <grpcpp/channel.h>

#include <chrono>
#include <condition_variable>
#include <memory>
#include <mutex>
#include <stop_token>
#include <string>
#include <thread>

/// The connections to the world program. See api/world/world.proto.
namespace estafet::wash {

/// The place for a part in the wash, behind the world link.
class GrpcPartPlace final : public PartPlace {
  public:
    GrpcPartPlace(const std::shared_ptr<grpc::Channel>& channel, std::string machine,
                  std::chrono::duration<double> limit = world_answer_limit);

    [[nodiscard]] Result<std::string> part(const std::stop_token& stop) override;
    [[nodiscard]] Result<double> start_step(int order, const std::stop_token& stop) override;
    [[nodiscard]] Result<double> delay_seconds(const std::stop_token& stop) override;

  private:
    std::unique_ptr<world::v1::WorldLink::Stub> stub_;
    std::string machine_;
    std::chrono::duration<double> limit_;
};

/// How often the wash shows the same state again, in real time. The world program thus knows that
/// this program still works.
inline constexpr std::chrono::milliseconds repeat_interval{2000};

/// Shows what the wash does in its signal light and in its moving parts. It has its own thread, so
/// the wash does not wait for it. After a lost connection, it shows the last state again.
class StateDisplay {
  public:
    /// The wash waits until its first order.
    StateDisplay(const std::shared_ptr<grpc::Channel>& channel, std::string machine, Log& log,
                 std::chrono::milliseconds repeat = repeat_interval);
    StateDisplay(const StateDisplay&) = delete;
    StateDisplay(StateDisplay&&) = delete;
    StateDisplay& operator=(const StateDisplay&) = delete;
    StateDisplay& operator=(StateDisplay&&) = delete;
    ~StateDisplay() = default;

    void show(WashState state);

  private:
    void run(const std::stop_token& stop);
    /// Sends the states over one connection until it ends.
    void send_states(grpc::ClientWriter<world::v1::ShowMachineStateRequest>& call,
                     const std::stop_token& stop);

    std::unique_ptr<world::v1::WorldLink::Stub> stub_;
    std::string machine_;
    Log& log_;
    std::chrono::milliseconds repeat_;
    std::mutex mutex_;
    std::condition_variable_any changed_;
    WashState state_{WashState::ready};
    bool is_new_{};
    // The last member, so that the thread stops before the others go away.
    std::jthread thread_;
};

} // namespace estafet::wash
