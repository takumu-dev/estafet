#include "world_link.hpp"

#include "kinematics.hpp"
#include "mover.hpp"
#include <estafet/failure.hpp>
#include <estafet/testing/server.hpp>
#include <estafet/world.grpc.pb.h>
#include <estafet/world.pb.h>

#include <catch2/catch_test_macros.hpp>
#include <grpcpp/server_context.h>
#include <grpcpp/support/status.h>

#include <chrono>
#include <expected>
#include <stop_token>
#include <string>
#include <thread>
#include <vector>

// The arm program uses api/world/world.proto correctly.
namespace estafet::arm {
namespace {

constexpr Joints example_joints{0.1, 0.2, 0.3, 0.4, 0.5};

/// The hardware of a world program with fixed answers. It writes down each request.
class FakeHardware final : public world::v1::ArmHardware::Service {
  public:
    grpc::Status MoveJoints(grpc::ServerContext* context,
                            const world::v1::MoveJointsRequest* request,
                            world::v1::MoveJointsResponse* response) override {
        requests.push_back(request->ShortDebugString());
        *response->mutable_positions() = request->positions();
        return answer(*context);
    }

    grpc::Status SetFingerForce(grpc::ServerContext* context,
                                const world::v1::SetFingerForceRequest* request,
                                world::v1::SetFingerForceResponse* /*response*/) override {
        requests.push_back(request->ShortDebugString());
        return answer(*context);
    }

    grpc::Status GetPart(grpc::ServerContext* context, const world::v1::GetPartRequest* request,
                         world::v1::GetPartResponse* response) override {
        if (request->part() != "B1") {
            return {grpc::StatusCode::NOT_FOUND, "The part is unknown."};
        }
        response->set_x(1);
        response->set_y(2);
        response->set_z(3);
        response->set_turn(4);
        response->set_height(5);
        return answer(*context);
    }

    std::vector<std::string> requests;
    bool answers{true};

  private:
    [[nodiscard]] grpc::Status answer(const grpc::ServerContext& context) const {
        while (!answers && !context.IsCancelled()) {
            std::this_thread::sleep_for(std::chrono::milliseconds{1});
        }
        return grpc::Status::OK;
    }
};

class FakePlaces final : public world::v1::WorldLink::Service {
  public:
    grpc::Status GetPlace(grpc::ServerContext* /*context*/,
                          const world::v1::GetPlaceRequest* request,
                          world::v1::GetPlaceResponse* response) override {
        response->set_part(request->place() == "waiting-1" ? "B1" : "");
        return grpc::Status::OK;
    }
};

class FakeMoves final : public world::v1::CalculatedMoves::Service {
  public:
    grpc::Status PutPart(grpc::ServerContext* /*context*/, const world::v1::PutPartRequest* request,
                         world::v1::PutPartResponse* /*response*/) override {
        last_request = request->ShortDebugString();
        if (request->place() == "waiting-2") {
            return {grpc::StatusCode::FAILED_PRECONDITION, "The place is full."};
        }
        return grpc::Status::OK;
    }

    std::string last_request;
};

TEST_CASE("the hardware gets the commands of its arm") {
    FakeHardware hardware;
    const testing::Server server{&hardware};
    GrpcWorldLink link{server.channel(), "arm-1"};

    CHECK(link.move_joints(example_joints, 1.5, {}) == example_joints);
    CHECK(link.set_finger_force(60.0, {}));
    CHECK(link.part("B1", {}) == PartPose{.x = 1, .y = 2, .z = 3, .turn = 4, .height = 5});

    CHECK(hardware.requests ==
          std::vector<std::string>{
              R"(arm: "arm-1" positions: 0.1 positions: 0.2 positions: 0.3 positions: 0.4 )"
              R"(positions: 0.5 duration: 1.5)",
              R"(arm: "arm-1" force: 60)"});
}

TEST_CASE("a refusal of the world program gives the reason") {
    FakeHardware hardware;
    const testing::Server server{&hardware};
    GrpcWorldLink link{server.channel(), "arm-1"};

    CHECK(link.part("X9", {}) ==
          std::unexpected{Failure{"The world program did not do a request: The part is unknown."}});
}

TEST_CASE("the arm does not wait forever for the world program") {
    FakeHardware hardware;
    hardware.answers = false;
    const testing::Server server{&hardware};
    GrpcWorldLink link{server.channel(), "arm-1", std::chrono::milliseconds{50}};

    CHECK_FALSE(link.move_joints(example_joints, 0.01, {}));
    CHECK_FALSE(link.set_finger_force(60.0, {}));
    CHECK_FALSE(link.part("B1", {}));
}

TEST_CASE("a stop ends the wait for the world program") {
    FakeHardware hardware;
    hardware.answers = false;
    const testing::Server server{&hardware};
    GrpcWorldLink link{server.channel(), "arm-1"};
    const std::stop_source stop;
    stop.request_stop();

    CHECK_FALSE(link.move_joints(example_joints, 1.0, stop.get_token()));
}

TEST_CASE("the places of the calculated world can be read and changed") {
    FakePlaces places;
    FakeMoves moves;
    const testing::Server server{&places, &moves};
    GrpcPlacesLink link{server.channel()};

    CHECK(link.part_in("waiting-1", {}) == "B1");
    CHECK(link.part_in("waiting-2", {}) == "");
    CHECK(link.put_part("B1", "cnc-1", {}));
    CHECK(moves.last_request == R"(part: "B1" place: "cnc-1")");
    CHECK(link.put_part("B1", "waiting-2", {}) ==
          std::unexpected{Failure{"The world program did not do a request: The place is full."}});
}

} // namespace
} // namespace estafet::arm
