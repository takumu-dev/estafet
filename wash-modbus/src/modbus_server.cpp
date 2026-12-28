#include "modbus_server.hpp"

#include "modbus.hpp"

#include <asio/awaitable.hpp>
#include <asio/buffer.hpp>
#include <asio/co_spawn.hpp>
#include <asio/detached.hpp>
#include <asio/ip/tcp.hpp>
#include <asio/post.hpp>
#include <asio/read.hpp>
#include <asio/redirect_error.hpp>
#include <asio/use_awaitable.hpp>
#include <asio/write.hpp>

#include <array>
#include <chrono>
#include <cstdint>
#include <memory>
#include <optional>
#include <system_error>
#include <thread>
#include <utility>
#include <vector>

namespace estafet::modbus {

Server::Server(std::uint16_t port, Registers& registers)
    : registers_{registers}, acceptor_{context_, {asio::ip::tcp::v4(), port}},
      port_{acceptor_.local_endpoint().port()} {
    asio::co_spawn(context_, accept(), asio::detached);
    // The thread ends when there is no connection and no wait for one.
    thread_ = std::jthread{[this] { context_.run(); }};
}

Server::~Server() { stop(std::chrono::milliseconds{0}); }

void Server::stop(std::chrono::milliseconds time_for_the_client) {
    asio::post(context_, [this, time_for_the_client] {
        acceptor_.close();
        if (!active_) {
            return;
        }
        close_timer_.expires_after(time_for_the_client);
        close_timer_.async_wait([this](const std::error_code& error) {
            if (!error && active_) {
                active_->close();
            }
        });
    });
    if (thread_.joinable()) {
        thread_.join();
    }
}

asio::awaitable<void> Server::accept() {
    while (acceptor_.is_open()) {
        std::error_code error;
        Socket socket{context_};
        co_await acceptor_.async_accept(socket, asio::redirect_error(asio::use_awaitable, error));
        // A client can come at the moment of the stop. Nothing would close its connection later.
        if (error || !acceptor_.is_open()) {
            continue;
        }
        if (active_) {
            active_->close();
        }
        active_ = std::make_shared<Socket>(std::move(socket));
        asio::co_spawn(context_, talk(active_), asio::detached);
    }
}

asio::awaitable<void> Server::talk(std::shared_ptr<Socket> socket) {
    // A lost connection is not an exception.
    std::error_code error;
    while (!error) {
        std::array<std::uint8_t, Header::size> start{};
        co_await asio::async_read(*socket, asio::buffer(start),
                                  asio::redirect_error(asio::use_awaitable, error));
        const auto header = error ? std::nullopt : read_header(start);
        if (!header) {
            break;
        }
        std::vector<std::uint8_t> request(header->length);
        co_await asio::async_read(*socket, asio::buffer(request),
                                  asio::redirect_error(asio::use_awaitable, error));
        if (error) {
            break;
        }
        const std::vector<std::uint8_t> bytes = answer(*header, request, registers_);
        co_await asio::async_write(*socket, asio::buffer(bytes),
                                   asio::redirect_error(asio::use_awaitable, error));
    }
    socket->close();
    if (active_ == socket) {
        active_.reset();
        close_timer_.cancel();
    }
}

} // namespace estafet::modbus
