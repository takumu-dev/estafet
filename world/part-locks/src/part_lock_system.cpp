#include "part_lock_system.hpp"

#include "part_locks.hpp"
#include <estafet/part_locks.pb.h>

#include <gz/common/Console.hh>
#include <gz/sim/Entity.hh>
#include <gz/sim/EntityComponentManager.hh>
#include <gz/sim/EventManager.hh>
#include <gz/sim/Types.hh>
#include <sdf/Element.hh>

#include <chrono>
#include <memory>
#include <mutex>
#include <utility>
#include <vector>

namespace estafet::locks {
namespace {

constexpr const char* command_topic = "/locks/command";
constexpr const char* state_topic = "/locks/state";
/// How often the state comes without a change, on the clock of the run.
constexpr std::chrono::milliseconds state_interval{100};

} // namespace

void PartLockSystem::Configure(const gz::sim::Entity& /*entity*/,
                               const std::shared_ptr<const sdf::Element>& /*settings*/,
                               gz::sim::EntityComponentManager& /*world*/,
                               gz::sim::EventManager& /*events*/) {
    state_ = node_.Advertise<v1::ClosedLocks>(state_topic);
    if (!state_ || !node_.Subscribe(command_topic, &PartLockSystem::receive, this)) {
        gzerr << "The locks of the parts cannot use their topics.\n";
    }
}

void PartLockSystem::PreUpdate(const gz::sim::UpdateInfo& info,
                               gz::sim::EntityComponentManager& world) {
    const std::vector<v1::LockCommand> commands = take_commands();
    for (const v1::LockCommand& command : commands) {
        obey(command, world);
    }
    if (!commands.empty() || !told_at_ || info.simTime - *told_at_ >= state_interval) {
        told_at_ = info.simTime;
        tell_state();
    }
}

void PartLockSystem::receive(const v1::LockCommand& command) {
    const std::scoped_lock guard{mutex_};
    commands_.push_back(command);
}

std::vector<v1::LockCommand> PartLockSystem::take_commands() {
    const std::scoped_lock guard{mutex_};
    return std::exchange(commands_, {});
}

void PartLockSystem::obey(const v1::LockCommand& command, gz::sim::EntityComponentManager& world) {
    if (command.has_close()) {
        const v1::CloseLock& close = command.close();
        const auto result = locks_.close(world, {.holder = close.holder(), .part = close.part()},
                                         close.holder_link());
        if (!result) {
            gzerr << "A lock did not close. " << result.error().reason << '\n';
        }
    } else if (command.has_open()) {
        locks_.open(world, {.holder = command.open().holder(), .part = command.open().part()});
    }
}

void PartLockSystem::tell_state() {
    v1::ClosedLocks state;
    for (const Lock& lock : locks_.closed()) {
        v1::ClosedLock& closed = *state.add_locks();
        closed.set_holder(lock.holder);
        closed.set_part(lock.part);
    }
    state_.Publish(state);
}

} // namespace estafet::locks
