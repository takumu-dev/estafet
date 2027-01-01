#include <catch2/catch_test_macros.hpp>
#include <gz/plugin/Loader.hh>
#include <gz/sim/System.hh>

namespace {

TEST_CASE("Gazebo finds the system with the names that are in the file of the 3D world") {
    gz::plugin::Loader loader;
    REQUIRE_FALSE(loader.LoadLib(ESTAFET_PLUGIN_FOLDER "/libestafet_part_locks.so").empty());

    const auto plugin = loader.Instantiate("estafet::locks::PartLockSystem");

    REQUIRE(plugin);
    CHECK(plugin->QueryInterface<gz::sim::ISystemConfigure>() != nullptr);
    CHECK(plugin->QueryInterface<gz::sim::ISystemPreUpdate>() != nullptr);
}

} // namespace
