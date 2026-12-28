#include "wash_service.hpp"

#include "client.hpp"
#include "examples.hpp"
#include "fakes.hpp"

#include <catch2/catch_test_macros.hpp>

#include <chrono>
#include <thread>

namespace estafet::wash {
namespace {

using modbus::testing::Client;
using testing::example;

TEST_CASE("a wash that stops ends its order first, and then the scheduler gets the last state") {
    testing::TestWash wash;
    WashService service{0, wash.washes};
    Client client{service.server()};
    REQUIRE(client.ask(example("start")) == example("started"));

    constexpr std::chrono::milliseconds last_state{500};
    std::jthread stopping{
        [&] { service.stop({.order = std::chrono::minutes{10}, .last_state = last_state}); }};
    // The order needs more time than the connection has after it.
    std::this_thread::sleep_for(2 * last_state);
    CHECK(client.ask(example("read-state")) == example("running"));
    wash.end_order_at(280.0);
    CHECK(client.ask(example("read-state")) == example("done"));

    stopping.join();
    CHECK(client.is_closed());
}

TEST_CASE("an open connection stays for 3 seconds after the last order") {
    testing::TestWash wash;
    WashService service{0, wash.washes};
    Client client{service.server()};
    REQUIRE(client.ask(example("read-state")) == example("ready"));

    const auto begin = std::chrono::steady_clock::now();
    service.stop();

    CHECK(std::chrono::steady_clock::now() - begin >= std::chrono::seconds{3});
    CHECK(client.is_closed());
}

} // namespace
} // namespace estafet::wash
