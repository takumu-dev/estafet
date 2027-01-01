#include "part_locks.hpp"

#include <catch2/catch_test_macros.hpp>
#include <gz/sim/Entity.hh>
#include <gz/sim/EntityComponentManager.hh>
#include <gz/sim/components/DetachableJoint.hh>
#include <gz/sim/components/Link.hh>
#include <gz/sim/components/Model.hh>
#include <gz/sim/components/Name.hh>
#include <gz/sim/components/ParentEntity.hh>

#include <string>
#include <vector>

namespace estafet::locks {
namespace {

namespace components = gz::sim::components;

/// A world with an arm, a rack and two parts, but without physics.
class World {
  public:
    World() {
        const gz::sim::Entity arm = add_model("arm-1");
        add_link(arm, "base");
        palm = add_link(arm, "palm");
        add_link(add_model("rack"), "body");
        part = add_link(add_model("B1"), "body");
        add_link(add_model("B2"), "body");
    }

    /// The links that the locks connect after this step.
    std::vector<components::DetachableJointInfo> joints() {
        entities.ProcessRemoveEntityRequests();
        std::vector<components::DetachableJointInfo> found;
        entities.Each<components::DetachableJoint>(
            [&](const gz::sim::Entity& /*joint*/, const components::DetachableJoint* component) {
                found.push_back(component->Data());
                return true;
            });
        return found;
    }

    gz::sim::EntityComponentManager entities;
    gz::sim::Entity palm;
    gz::sim::Entity part;

  private:
    gz::sim::Entity add_model(const std::string& name) {
        const gz::sim::Entity model = entities.CreateEntity();
        entities.CreateComponent(model, components::Model{});
        entities.CreateComponent(model, components::Name{name});
        return model;
    }

    gz::sim::Entity add_link(gz::sim::Entity model, const std::string& name) {
        const gz::sim::Entity link = entities.CreateEntity();
        entities.CreateComponent(link, components::Link{});
        entities.CreateComponent(link, components::Name{name});
        entities.CreateComponent(link, components::ParentEntity{model});
        return link;
    }
};

TEST_CASE("A closed lock connects the part to the link of its holder") {
    World world;
    PartLocks locks;

    REQUIRE(locks.close(world.entities, {.holder = "arm-1", .part = "B1"}, "palm"));

    const auto joints = world.joints();
    REQUIRE(joints.size() == 1);
    CHECK(joints.front().parentLink == world.palm);
    CHECK(joints.front().childLink == world.part);
    CHECK(joints.front().jointType == "fixed");
    CHECK(locks.closed() == std::vector<Lock>{{.holder = "arm-1", .part = "B1"}});
}

TEST_CASE("A closed lock stays the same when the command comes again") {
    World world;
    PartLocks locks;
    REQUIRE(locks.close(world.entities, {.holder = "rack", .part = "B1"}, "body"));

    REQUIRE(locks.close(world.entities, {.holder = "rack", .part = "B1"}, "body"));

    CHECK(world.joints().size() == 1);
    CHECK(locks.closed().size() == 1);
}

TEST_CASE("A part never gets a second lock") {
    World world;
    PartLocks locks;
    REQUIRE(locks.close(world.entities, {.holder = "rack", .part = "B1"}, "body"));

    const auto result = locks.close(world.entities, {.holder = "arm-1", .part = "B1"}, "palm");

    REQUIRE_FALSE(result);
    CHECK(result.error().reason == "The part B1 is locked to rack, not to arm-1.");
    CHECK(world.joints().size() == 1);
    CHECK(locks.closed() == std::vector<Lock>{{.holder = "rack", .part = "B1"}});
}

TEST_CASE("One holder can have more than one part") {
    World world;
    PartLocks locks;

    REQUIRE(locks.close(world.entities, {.holder = "rack", .part = "B2"}, "body"));
    REQUIRE(locks.close(world.entities, {.holder = "rack", .part = "B1"}, "body"));

    CHECK(world.joints().size() == 2);
    CHECK(locks.closed() ==
          std::vector<Lock>{{.holder = "rack", .part = "B1"}, {.holder = "rack", .part = "B2"}});
}

TEST_CASE("A part gets its next lock after the first one opened") {
    World world;
    PartLocks locks;
    REQUIRE(locks.close(world.entities, {.holder = "rack", .part = "B1"}, "body"));

    locks.open(world.entities, {.holder = "rack", .part = "B1"});

    CHECK(world.joints().empty());
    CHECK(locks.closed().empty());
    REQUIRE(locks.close(world.entities, {.holder = "arm-1", .part = "B1"}, "palm"));
    CHECK(world.joints().size() == 1);
}

TEST_CASE("Only the holder of the part can release it") {
    World world;
    PartLocks locks;
    REQUIRE(locks.close(world.entities, {.holder = "rack", .part = "B1"}, "body"));

    locks.open(world.entities, {.holder = "arm-1", .part = "B1"});
    locks.open(world.entities, {.holder = "rack", .part = "B2"});

    CHECK(world.joints().size() == 1);
    CHECK(locks.closed() == std::vector<Lock>{{.holder = "rack", .part = "B1"}});
}

TEST_CASE("A lock with an object, a link or a part that does not exist is refused") {
    World world;
    PartLocks locks;

    const auto no_holder = locks.close(world.entities, {.holder = "arm-9", .part = "B1"}, "palm");
    const auto no_link = locks.close(world.entities, {.holder = "arm-1", .part = "B1"}, "fork");
    const auto no_part = locks.close(world.entities, {.holder = "arm-1", .part = "B9"}, "palm");

    REQUIRE_FALSE(no_holder);
    CHECK(no_holder.error().reason == "There is no object arm-9.");
    REQUIRE_FALSE(no_link);
    CHECK(no_link.error().reason == "The object arm-1 has no link fork.");
    REQUIRE_FALSE(no_part);
    CHECK(no_part.error().reason == "There is no object B9.");
    CHECK(world.joints().empty());
    CHECK(locks.closed().empty());
}

} // namespace
} // namespace estafet::locks
