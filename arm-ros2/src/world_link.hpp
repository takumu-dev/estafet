#pragma once

#include "mover.hpp"
#include "planned_mover.hpp"
#include <estafet/world.grpc.pb.h>

#include <grpcpp/channel.h>

#include <chrono>
#include <memory>
#include <stop_token>
#include <string>

/// The connections to the world program. See api/world/world.proto.
namespace estafet::arm {

/// The longest time for an answer of the world program, in real time. A movement gets more time,
/// because the 3D world can be slower than real time.
inline constexpr std::chrono::duration<double> answer_limit{10.0};

/// The hardware of one arm, behind the world link.
class GrpcWorldLink final : public WorldLink {
  public:
    GrpcWorldLink(const std::shared_ptr<grpc::Channel>& channel, std::string arm,
                  std::chrono::duration<double> limit = answer_limit);

    [[nodiscard]] Result<Joints> move_joints(const Joints& target, double seconds,
                                             const std::stop_token& stop) override;
    [[nodiscard]] Result<void> set_finger_force(double force, const std::stop_token& stop) override;
    [[nodiscard]] Result<PartPose> part(const std::string& name,
                                        const std::stop_token& stop) override;

  private:
    std::unique_ptr<world::v1::ArmHardware::Stub> stub_;
    std::string arm_;
    std::chrono::duration<double> limit_;
};

/// The places of the calculated world, behind the world link.
class GrpcPlacesLink final : public PlacesLink {
  public:
    explicit GrpcPlacesLink(const std::shared_ptr<grpc::Channel>& channel,
                            std::chrono::duration<double> limit = answer_limit);

    [[nodiscard]] Result<std::string> part_in(const std::string& place,
                                              const std::stop_token& stop) override;
    [[nodiscard]] Result<void> put_part(const std::string& part, const std::string& place,
                                        const std::stop_token& stop) override;

  private:
    std::unique_ptr<world::v1::WorldLink::Stub> places_;
    std::unique_ptr<world::v1::CalculatedMoves::Stub> moves_;
    std::chrono::duration<double> limit_;
};

} // namespace estafet::arm
