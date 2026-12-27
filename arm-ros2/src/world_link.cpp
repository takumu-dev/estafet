#include "world_link.hpp"

#include "failure.hpp"
#include "kinematics.hpp"
#include "mover.hpp"
#include <estafet/world.grpc.pb.h>
#include <estafet/world.pb.h>

#include <grpcpp/client_context.h>
#include <grpcpp/support/status.h>

#include <algorithm>
#include <chrono>
#include <expected>
#include <format>
#include <memory>
#include <stop_token>
#include <string>
#include <utility>

namespace estafet::arm {
namespace {

constexpr double slowest_world = 1.0 / 3.0;

/// Asks one question. A stop or the time limit ends the wait for the answer.
template <typename Response, typename Stub, typename Request>
[[nodiscard]] Result<Response>
ask(Stub& stub, grpc::Status (Stub::*method)(grpc::ClientContext*, const Request&, Response*),
    const Request& request, std::chrono::duration<double> limit, const std::stop_token& stop) {
    grpc::ClientContext context;
    context.set_deadline(std::chrono::system_clock::now() +
                         std::chrono::duration_cast<std::chrono::system_clock::duration>(limit));
    const std::stop_callback cancel{stop, [&context] { context.TryCancel(); }};
    Response response;
    const grpc::Status status = (stub.*method)(&context, request, &response);
    if (!status.ok()) {
        return std::unexpected{Failure{
            std::format("The world program did not do a request: {}", status.error_message()),
        }};
    }
    return response;
}

} // namespace

GrpcWorldLink::GrpcWorldLink(const std::shared_ptr<grpc::Channel>& channel, std::string arm,
                             std::chrono::duration<double> limit)
    : stub_{world::v1::ArmHardware::NewStub(channel)}, arm_{std::move(arm)}, limit_{limit} {}

Result<Joints> GrpcWorldLink::move_joints(const Joints& target, double seconds,
                                          const std::stop_token& stop) {
    world::v1::MoveJointsRequest request;
    request.set_arm(arm_);
    request.mutable_positions()->Add(target.begin(), target.end());
    request.set_duration(seconds);
    const std::chrono::duration<double> limit{(seconds / slowest_world) + limit_.count()};
    return ask(*stub_, &world::v1::ArmHardware::Stub::MoveJoints, request, limit, stop)
        .and_then([](const world::v1::MoveJointsResponse& response) -> Result<Joints> {
            Joints joints{};
            if (std::cmp_not_equal(response.positions_size(), joints.size())) {
                return std::unexpected{Failure{"The world program has a different arm."}};
            }
            std::ranges::copy(response.positions(), joints.begin());
            return joints;
        });
}

Result<void> GrpcWorldLink::set_finger_force(double force, const std::stop_token& stop) {
    world::v1::SetFingerForceRequest request;
    request.set_arm(arm_);
    request.set_force(force);
    return ask(*stub_, &world::v1::ArmHardware::Stub::SetFingerForce, request, limit_, stop)
        .transform([](const world::v1::SetFingerForceResponse&) {});
}

Result<PartPose> GrpcWorldLink::part(const std::string& name, const std::stop_token& stop) {
    world::v1::GetPartRequest request;
    request.set_part(name);
    return ask(*stub_, &world::v1::ArmHardware::Stub::GetPart, request, limit_, stop)
        .transform([](const world::v1::GetPartResponse& pose) {
            return PartPose{
                .x = pose.x(),
                .y = pose.y(),
                .z = pose.z(),
                .turn = pose.turn(),
                .height = pose.height(),
            };
        });
}

GrpcPlacesLink::GrpcPlacesLink(const std::shared_ptr<grpc::Channel>& channel,
                               std::chrono::duration<double> limit)
    : places_{world::v1::WorldLink::NewStub(channel)},
      moves_{world::v1::CalculatedMoves::NewStub(channel)}, limit_{limit} {}

Result<std::string> GrpcPlacesLink::part_in(const std::string& place, const std::stop_token& stop) {
    world::v1::GetPlaceRequest request;
    request.set_place(place);
    return ask(*places_, &world::v1::WorldLink::Stub::GetPlace, request, limit_, stop)
        .transform([](const world::v1::GetPlaceResponse& response) { return response.part(); });
}

Result<void> GrpcPlacesLink::put_part(const std::string& part, const std::string& place,
                                      const std::stop_token& stop) {
    world::v1::PutPartRequest request;
    request.set_part(part);
    request.set_place(place);
    return ask(*moves_, &world::v1::CalculatedMoves::Stub::PutPart, request, limit_, stop)
        .transform([](const world::v1::PutPartResponse&) {});
}

} // namespace estafet::arm
