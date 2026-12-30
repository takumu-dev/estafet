#pragma once

#include "modbus.hpp"
#include "modbus_server.hpp"

#include <asio/buffer.hpp>
#include <asio/io_context.hpp>
#include <asio/ip/address_v4.hpp>
#include <asio/ip/tcp.hpp>
#include <asio/read.hpp>
#include <asio/write.hpp>

#include <array>
#include <cstddef>
#include <cstdint>
#include <system_error>
#include <vector>

namespace estafet::modbus::testing {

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

} // namespace estafet::modbus::testing
