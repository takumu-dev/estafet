#pragma once

#include "part_locks.hpp"
#include <estafet/part_locks.pb.h>

#include <gz/sim/Entity.hh>
#include <gz/sim/EntityComponentManager.hh>
#include <gz/sim/EventManager.hh>
#include <gz/sim/System.hh>
#include <gz/sim/Types.hh>
#include <gz/transport/Node.hh>
#include <sdf/Element.hh>

#include <chrono>
#include <memory>
#include <mutex>
#include <optional>
#include <vector>

namespace estafet::locks {

/// The part of the Gazebo server that makes all locks. See api/part-locks/part_locks.proto.
class PartLockSystem final : public gz::sim::System,
                             public gz::sim::ISystemConfigure,
                             public gz::sim::ISystemPreUpdate {
  public:
    /// Opens the two topics.
    void Configure(const gz::sim::Entity& entity,
                   const std::shared_ptr<const sdf::Element>& settings,
                   gz::sim::EntityComponentManager& world, gz::sim::EventManager& events) override;

    /// Does all new commands before the physics of this step, and tells the state.
    void PreUpdate(const gz::sim::UpdateInfo& info,
                   gz::sim::EntityComponentManager& world) override;

  private:
    /// Gazebo Transport calls this from its own thread, so it only keeps the command for the next
    /// step.
    void receive(const v1::LockCommand& command);
    [[nodiscard]] std::vector<v1::LockCommand> take_commands();
    void obey(const v1::LockCommand& command, gz::sim::EntityComponentManager& world);
    void tell_state();

    PartLocks locks_;
    std::mutex mutex_;
    std::vector<v1::LockCommand> commands_;
    std::optional<std::chrono::steady_clock::duration> told_at_;
    gz::transport::Node::Publisher state_;
    // The last member, so that no command comes after the end of the others.
    gz::transport::Node node_;
};

} // namespace estafet::locks
