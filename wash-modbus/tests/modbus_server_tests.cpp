#include "modbus_server.hpp"

#include "examples.hpp"
#include "fakes.hpp"
#include "modbus.hpp"
#include "wash_registers.hpp"

#include <asio/buffer.hpp>
#include <asio/io_context.hpp>
#include <asio/ip/address_v4.hpp>
#include <asio/ip/tcp.hpp>
#include <asio/read.hpp>
#include <asio/write.hpp>
#include <catch2/catch_test_macros.hpp>

#include <array>
#include <chrono>
#include <cstddef>
#include <cstdint>
#include <system_error>
#include <thread>
#include <vector>

namespace estafet::modbus {
namespace {

using wash::testing::example;

/// The scheduler at the other end of the connection.
class Client {
  public:
    explicit Client(const Server& server) {
        socket_.connect({asio::ip::address_v4::loopback(), server.port()});
    }

    void send(const std::vector<std::uint8_t>& bytes) {
        std::error_code error;
        asio::write(socket_, asio::buffer(bytes), error);
    }

    /// Returns the answer to a message. It is empty when the server closed the connection.
    [[nodiscard]] std::vector<std::uint8_t> ask(const std::vector<std::uint8_t>& message) {
        send(message);
        std::vector<std::uint8_t> answer(Header::size);
        std::error_code error;
        asio::read(socket_, asio::buffer(answer), error);
        if (error) {
            return {};
        }
        const std::size_t length = answer.at(5) - 1U;
        answer.resize(Header::size + length);
        asio::read(socket_, asio::buffer(answer) + Header::size, error);
        return answer;
    }

    /// Waits until the server closes the connection.
    [[nodiscard]] bool is_closed() {
        std::array<std::uint8_t, 1> byte{};
        std::error_code error;
        asio::read(socket_, asio::buffer(byte), error);
        return static_cast<bool>(error);
    }

    void close() { socket_.close(); }

  private:
    asio::io_context context_;
    asio::ip::tcp::socket socket_{context_};
};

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

TEST_CASE("the last state of a wash that stops goes to an open connection") {
    TestServer test;
    Client client{test.server};
    REQUIRE(client.ask(example("start")) == example("started"));
    test.wash.end_order_at(280.0);

    std::jthread stopping{[&] {
        test.wash.washes.stop(std::chrono::seconds{30});
        test.server.stop(std::chrono::seconds{30});
    }};
    // The stop is active for some time before the next question of the scheduler.
    std::this_thread::sleep_for(std::chrono::milliseconds{50});
    CHECK(client.ask(example("read-state")) == example("done"));
    client.close();
    // The program does not wait for a client that is away.
    stopping.join();

    CHECK_THROWS_AS(Client{test.server}, std::system_error);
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
