#include "part_lock_system.hpp"

#include "part_locks.hpp"
#include <estafet/part_locks.pb.h>

#include <catch2/catch_approx.hpp>
#include <catch2/catch_test_macros.hpp>
#include <gz/sim/Entity.hh>
#include <gz/sim/EntityComponentManager.hh>
#include <gz/sim/ServerConfig.hh>
#include <gz/sim/TestFixture.hh>
#include <gz/sim/Types.hh>
#include <gz/sim/Util.hh>
#include <gz/sim/components/Model.hh>
#include <gz/sim/components/Name.hh>
#include <gz/transport/Node.hh>

#include <chrono>
#include <functional>
#include <memory>
#include <mutex>
#include <string>
#include <thread>
#include <utility>
#include <vector>

namespace estafet::locks {
namespace {

/// A part in the air, and a rack and a table that never move. Only a lock keeps the part there.
constexpr const char* world_file = R"(<?xml version='1.0'?>
<sdf version='1.11'><world name='estafet'>
  <physics name='steps' type='ignored'>
    <max_step_size>0.002</max_step_size><real_time_factor>0</real_time_factor>
  </physics>
  <plugin filename='gz-sim-physics-system' name='gz::sim::systems::Physics'/>
  <model name='rack'><static>true</static><link name='body'/></model>
  <model name='table'><static>true</static><link name='body'/></model>
  <model name='B1'><pose>0 0 100 0 0 0</pose><link name='body'/></model>
</world></sdf>)";
constexpr double start_height = 100.0;

/// The locks that are in the newest state from the plugin.
class SeenState {
  public:
    SeenState() { node_.Subscribe("/locks/state", &SeenState::receive, this); }

    [[nodiscard]] bool came() const {
        const std::scoped_lock guard{mutex_};
        return came_;
    }

    [[nodiscard]] std::vector<Lock> locks() const {
        const std::scoped_lock guard{mutex_};
        return locks_;
    }

  private:
    void receive(const v1::ClosedLocks& state) {
        const std::scoped_lock guard{mutex_};
        came_ = true;
        locks_.clear();
        for (const v1::ClosedLock& lock : state.locks()) {
            locks_.push_back({.holder = lock.holder(), .part = lock.part()});
        }
    }

    mutable std::mutex mutex_;
    bool came_ = false;
    std::vector<Lock> locks_;
    // The last member, so that no message comes after the end of the others.
    gz::transport::Node node_;
};

/// A Gazebo server with physics and the system for the locks.
class Simulator {
  public:
    Simulator() : fixture_{config()} {
        fixture_
            .OnPreUpdate([this](const gz::sim::UpdateInfo& /*info*/,
                                gz::sim::EntityComponentManager& world) {
                if (const auto change = std::exchange(change_, nullptr)) {
                    change(world);
                }
            })
            .OnPostUpdate([this](const gz::sim::UpdateInfo& /*info*/,
                                 const gz::sim::EntityComponentManager& world) {
                const gz::sim::Entity part = world.EntityByComponents(
                    gz::sim::components::Model{}, gz::sim::components::Name{"B1"});
                height_ = gz::sim::worldPose(part, world).Z();
            })
            .Finalize();
        REQUIRE(fixture_.Server()->AddSystem(std::make_shared<PartLockSystem>()));
        commands_ = node_.Advertise<v1::LockCommand>("/locks/command");
        REQUIRE(run_until([this] { return commands_.HasConnections(); }));
    }

    void close(const std::string& holder) {
        v1::LockCommand command;
        command.mutable_close()->set_holder(holder);
        command.mutable_close()->set_holder_link("body");
        command.mutable_close()->set_part("B1");
        commands_.Publish(command);
    }

    void open(const std::string& holder) {
        v1::LockCommand command;
        command.mutable_open()->set_holder(holder);
        command.mutable_open()->set_part("B1");
        commands_.Publish(command);
    }

    /// Does this one time, before the physics of the next step.
    void change_in_next_step(std::function<void(gz::sim::EntityComponentManager&)> change) {
        change_ = std::move(change);
    }

    void run(unsigned steps) { fixture_.Server()->Run(true, steps, false); }

    /// Does steps until the condition holds. The messages have their own threads, so this also
    /// waits.
    [[nodiscard]] bool run_until(const std::function<bool()>& condition) {
        const auto end = std::chrono::steady_clock::now() + std::chrono::seconds{30};
        while (!condition()) {
            if (std::chrono::steady_clock::now() > end) {
                return false;
            }
            run(1);
            std::this_thread::sleep_for(std::chrono::milliseconds{1});
        }
        return true;
    }

    [[nodiscard]] double height() const { return height_; }

  private:
    static gz::sim::ServerConfig config() {
        gz::sim::ServerConfig config;
        config.SetSdfString(world_file);
        return config;
    }

    double height_ = 0.0;
    std::function<void(gz::sim::EntityComponentManager&)> change_;
    gz::sim::TestFixture fixture_;
    gz::transport::Node node_;
    gz::transport::Node::Publisher commands_;
};

/// The state when this object has the part.
std::vector<Lock> locked_to(const std::string& holder) {
    return {{.holder = holder, .part = "B1"}};
}

TEST_CASE("A lock keeps the part where it is, until a command opens it") {
    Simulator simulator;
    const SeenState state;
    REQUIRE(simulator.height() < start_height);

    simulator.close("rack");
    REQUIRE(simulator.run_until([&] { return state.locks() == locked_to("rack"); }));
    const double locked_at = simulator.height();
    simulator.run(500);
    CHECK(simulator.height() == Catch::Approx(locked_at).margin(0.001));

    simulator.open("rack");
    REQUIRE(simulator.run_until([&] { return state.locks().empty(); }));
    simulator.run(500);
    CHECK(simulator.height() < locked_at - 1.0);
}

TEST_CASE("A program that connects late gets the closed locks without a new command") {
    Simulator simulator;
    simulator.close("rack");
    const SeenState early;
    REQUIRE(simulator.run_until([&] { return early.locks() == locked_to("rack"); }));

    const SeenState late;

    REQUIRE(simulator.run_until([&] { return late.came(); }));
    CHECK(late.locks() == locked_to("rack"));
}

TEST_CASE("The next holder can get the part in the same step in which the first one releases it") {
    Simulator simulator;
    PartLocks locks;
    simulator.change_in_next_step([&](gz::sim::EntityComponentManager& world) {
        REQUIRE(locks.close(world, {.holder = "rack", .part = "B1"}, "body"));
    });
    simulator.run(10);
    const double locked_at = simulator.height();

    simulator.change_in_next_step([&](gz::sim::EntityComponentManager& world) {
        locks.open(world, {.holder = "rack", .part = "B1"});
        REQUIRE(locks.close(world, {.holder = "table", .part = "B1"}, "body"));
    });
    simulator.run(500);

    CHECK(simulator.height() == Catch::Approx(locked_at).margin(0.00001));
}

TEST_CASE("A refused command does not stop the next one") {
    Simulator simulator;
    const SeenState state;

    simulator.close("no-rack");
    simulator.close("rack");

    REQUIRE(simulator.run_until([&] { return state.locks() == locked_to("rack"); }));
}

} // namespace
} // namespace estafet::locks
