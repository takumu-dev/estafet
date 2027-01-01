#include "part_locks.hpp"

#include <gz/sim/Entity.hh>
#include <gz/sim/EntityComponentManager.hh>
#include <gz/sim/components/DetachableJoint.hh>
#include <gz/sim/components/Link.hh>
#include <gz/sim/components/Model.hh>
#include <gz/sim/components/Name.hh>
#include <gz/sim/components/ParentEntity.hh>

#include <expected>
#include <format>
#include <string>
#include <utility>
#include <vector>

namespace estafet::locks {
namespace {

namespace components = gz::sim::components;

/// The launcher gives this name to the link of each part.
constexpr const char* part_link = "body";

std::unexpected<Refusal> refuse(std::string reason) {
    return std::unexpected{Refusal{.reason = std::move(reason)}};
}

[[nodiscard]] std::expected<gz::sim::Entity, Refusal>
find_link(const gz::sim::EntityComponentManager& world, const std::string& model_name,
          const std::string& link_name) {
    const gz::sim::Entity model =
        world.EntityByComponents(components::Model{}, components::Name{model_name});
    if (model == gz::sim::kNullEntity) {
        return refuse(std::format("There is no object {}.", model_name));
    }
    const gz::sim::Entity link = world.EntityByComponents(
        components::Link{}, components::ParentEntity{model}, components::Name{link_name});
    if (link == gz::sim::kNullEntity) {
        return refuse(std::format("The object {} has no link {}.", model_name, link_name));
    }
    return link;
}

} // namespace

std::expected<void, Refusal> PartLocks::close(gz::sim::EntityComponentManager& world,
                                              const Lock& lock, const std::string& holder_link) {
    if (const auto found = closed_.find(lock.part); found != closed_.end()) {
        if (found->second.holder == lock.holder) {
            return {};
        }
        return refuse(std::format("The part {} is locked to {}, not to {}.", lock.part,
                                  found->second.holder, lock.holder));
    }
    const auto parent = find_link(world, lock.holder, holder_link);
    if (!parent) {
        return std::unexpected{parent.error()};
    }
    const auto child = find_link(world, lock.part, part_link);
    if (!child) {
        return std::unexpected{child.error()};
    }
    // The physics system makes a fixed joint from this entity in the same step.
    const gz::sim::Entity joint = world.CreateEntity();
    world.CreateComponent(
        joint, components::DetachableJoint{{.parentLink = *parent, .childLink = *child}});
    closed_.emplace(lock.part, Closed{.holder = lock.holder, .joint = joint});
    return {};
}

void PartLocks::open(gz::sim::EntityComponentManager& world, const Lock& lock) {
    const auto found = closed_.find(lock.part);
    if (found == closed_.end() || found->second.holder != lock.holder) {
        return;
    }
    world.RequestRemoveEntity(found->second.joint);
    closed_.erase(found);
}

std::vector<Lock> PartLocks::closed() const {
    std::vector<Lock> locks;
    locks.reserve(closed_.size());
    for (const auto& [part, lock] : closed_) {
        locks.push_back({.holder = lock.holder, .part = part});
    }
    return locks;
}

} // namespace estafet::locks
