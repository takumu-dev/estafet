#include "modbus_server.hpp"

#include "client.hpp"
#include "examples.hpp"
#include "fakes.hpp"
#include "wash_registers.hpp"

#include <catch2/catch_test_macros.hpp>

#include <chrono>
#include <cstdint>
#include <optional>
#include <system_error>
#include <thread>
#include <vector>

namespace estafet::modbus {
namespace {

using testing::Client;
using wash::testing::example;

/// A wash behind a real port.
struct TestServer {
    wash::testing::TestWash wash;
    wash::WashRegisters registers{wash.washes};
    Server server{0, registers};
};

TEST_CASE("a client can ask again and again over one connection") {
    const TestServer test;
    Client client{test.server};

    CHECK(client.ask(example("start")) == example("started"));
    CHECK(client.ask(example("read-state")) == example("running"));
    CHECK(client.ask(example("read-state")) == example("running"));
}

TEST_CASE("a message can come in more than one piece") {
    const TestServer test;
    Client client{test.server};
    auto message = example("read-state");
    const std::uint8_t last = message.back();
    message.pop_back();

    client.send(message);
    std::this_thread::sleep_for(std::chrono::milliseconds{20});

    CHECK(client.ask({last}) == example("ready"));
}

TEST_CASE("the order continues after a lost connection, and does not start again") {
    const TestServer test;
    {
        Client client{test.server};
        REQUIRE(client.ask(example("start")) == example("started"));
    }
    Client client{test.server};

    CHECK(client.ask(example("start")) == example("started"));
    CHECK(client.ask(example("read-state")) == example("running"));
    CHECK(test.wash.place.started.size() == 1);
}

TEST_CASE("a new connection closes the earlier one") {
    const TestServer test;
    Client earlier{test.server};
    REQUIRE(earlier.ask(example("read-state")) == example("ready"));
    Client later{test.server};

    CHECK(earlier.is_closed());
    CHECK(later.ask(example("read-state")) == example("ready"));
}

TEST_CASE("a message that is not Modbus TCP closes the connection") {
    const TestServer test;
    Client client{test.server};

    CHECK(client.ask({'G', 'E', 'T', ' ', '/', ' ', 'H'}).empty());
}

TEST_CASE("the end of the server does not wait for a client that is away") {
    TestServer test;
    Client client{test.server};
    REQUIRE(client.ask(example("read-state")) == example("ready"));

    // This limit is longer than the limit of a test.
    std::jthread stopping{[&] { test.server.stop(std::chrono::minutes{10}); }};
    std::this_thread::sleep_for(std::chrono::milliseconds{50});
    CHECK(client.ask(example("read-state")) == example("ready"));
    client.close();
    stopping.join();

    CHECK_THROWS_AS(Client{test.server}, std::system_error);
}

TEST_CASE("a client that comes at the moment of the stop does not hold the server") {
    // The moment is short, so one try does not find it.
    for (int round = 0; round < 200; ++round) {
        TestServer test;
        // It stays open, so a server that waits for it would never stop.
        std::optional<Client> client;
        const std::jthread connecting{[&] {
            try {
                client.emplace(test.server);
            } catch (const std::system_error&) { // NOLINT(bugprone-empty-catch)
                // The server stopped before the client came.
            }
        }};

        test.server.stop(std::chrono::milliseconds{1});
    }
}

TEST_CASE("a connection that stays open does not stop the end of the program") {
    TestServer test;
    Client client{test.server};
    REQUIRE(client.ask(example("read-state")) == example("ready"));

    test.server.stop(std::chrono::milliseconds{10});

    CHECK(client.is_closed());
}

} // namespace
} // namespace estafet::modbus
