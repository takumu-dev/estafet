#include "world_link.hpp"

#include "washes.hpp"
#include <estafet/failure.hpp>
#include <estafet/log.hpp>
#include <estafet/testing/server.hpp>
#include <estafet/world.grpc.pb.h>
#include <estafet/world.pb.h>

#include <catch2/catch_test_macros.hpp>
#include <grpcpp/server_context.h>
#include <grpcpp/support/status.h>
#include <grpcpp/support/sync_stream.h>

#include <chrono>
#include <cstddef>
#include <expected>
#include <mutex>
#include <sstream>
#include <string>
#include <thread>
#include <vector>

// The wash program uses api/world/world.proto correctly.
namespace estafet::wash {
namespace {

/// A world program with one wash. It writes down each state that the wash shows.
class FakeWorld final : public world::v1::WorldLink::Service {
  public:
    /// The connection of the display is lost after so many states.
    explicit FakeWorld(std::size_t loses_after = 0) : loses_after_{loses_after} {}

    grpc::Status GetPlace(grpc::ServerContext* /*context*/,
                          const world::v1::GetPlaceRequest* request,
                          world::v1::GetPlaceResponse* response) override {
        response->set_part(request->place() == "wash-1" ? "A1" : "");
        return grpc::Status::OK;
    }

    grpc::Status StartProcess(grpc::ServerContext* /*context*/,
                              const world::v1::StartProcessRequest* request,
                              world::v1::StartProcessResponse* response) override {
        if (request->machine() != "wash-1") {
            return {grpc::StatusCode::NOT_FOUND, "The machine is unknown."};
        }
        response->set_extra_seconds(request->order());
        return grpc::Status::OK;
    }

    grpc::Status GetDelay(grpc::ServerContext* /*context*/,
                          const world::v1::GetDelayRequest* request,
                          world::v1::GetDelayResponse* response) override {
        response->set_seconds(request->device() == "wash-1" ? 180.0 : 0.0);
        return grpc::Status::OK;
    }

    grpc::Status ShowMachineState(grpc::ServerContext* /*context*/,
                                  grpc::ServerReader<world::v1::ShowMachineStateRequest>* requests,
                                  world::v1::ShowMachineStateResponse* /*response*/) override {
        world::v1::ShowMachineStateRequest request;
        while (requests->Read(&request)) {
            const std::scoped_lock lock{mutex_};
            states_.push_back(request.ShortDebugString());
            if (states_.size() == loses_after_) {
                return {grpc::StatusCode::UNAVAILABLE, "The world is away."};
            }
        }
        return grpc::Status::OK;
    }

    /// Returns the states when the world has this many.
    [[nodiscard]] std::vector<std::string> states(std::size_t count) {
        while (true) {
            {
                const std::scoped_lock lock{mutex_};
                if (states_.size() >= count) {
                    return states_;
                }
            }
            std::this_thread::sleep_for(std::chrono::milliseconds{1});
        }
    }

  private:
    std::size_t loses_after_;
    std::mutex mutex_;
    std::vector<std::string> states_;
};

constexpr const char* waits = R"(machine: "wash-1" state: MACHINE_STATE_WAITS)";
constexpr const char* works = R"(machine: "wash-1" state: MACHINE_STATE_WORKS)";
constexpr const char* error = R"(machine: "wash-1" state: MACHINE_STATE_ERROR)";

TEST_CASE("the wash gets its part and the additional times from the world program") {
    FakeWorld world;
    const estafet::testing::Server server{&world};
    GrpcPartPlace place{server.channel(), "wash-1"};

    CHECK(place.part({}) == "A1");
    CHECK(place.start_step(7, {}) == 7.0);
    CHECK(place.delay_seconds({}) == 180.0);
}

TEST_CASE("a refusal of the world program gives the reason") {
    FakeWorld world;
    const estafet::testing::Server server{&world};
    GrpcPartPlace place{server.channel(), "wash-9"};

    CHECK(place.start_step(7, {}) ==
          std::unexpected{
              Failure{"The world program did not do a request: The machine is unknown."}});
}

/// The display of a wash. The states come again after a time that is longer than the test.
struct TestDisplay {
    explicit TestDisplay(FakeWorld& fake_world,
                         std::chrono::milliseconds repeat = std::chrono::minutes{10})
        : world{&fake_world}, server{&fake_world},
          display{server.channel(), "wash-1", log, repeat} {}

    FakeWorld* world;
    estafet::testing::Server server;
    std::ostringstream output;
    Log log{output, "wash-1", "run-1"};
    StateDisplay display;
};

TEST_CASE("the wash shows each new state") {
    FakeWorld world;
    TestDisplay test{world};

    REQUIRE(world.states(1) == std::vector<std::string>{waits});
    test.display.show(WashState::running);
    REQUIRE(world.states(2) == std::vector<std::string>{waits, works});
    test.display.show(WashState::done);
    REQUIRE(world.states(3) == std::vector<std::string>{waits, works, waits});
    test.display.show(WashState::failed);

    CHECK(world.states(4) == std::vector<std::string>{waits, works, waits, error});
}

TEST_CASE("the wash shows its state again and again") {
    FakeWorld world;
    const TestDisplay test{world, std::chrono::milliseconds{1}};

    CHECK(world.states(3).at(2) == waits);
}

TEST_CASE("the wash shows its state again after a lost connection") {
    FakeWorld world{1};
    TestDisplay test{world, std::chrono::milliseconds{1}};
    REQUIRE(world.states(1) == std::vector<std::string>{waits});

    // The connection is lost now, and the wash waits before the next try.
    test.display.show(WashState::failed);

    CHECK(world.states(2).at(1) == error);
}

} // namespace
} // namespace estafet::wash
