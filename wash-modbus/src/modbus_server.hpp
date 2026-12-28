#pragma once

#include "modbus.hpp"

#include <asio/awaitable.hpp>
#include <asio/io_context.hpp>
#include <asio/ip/tcp.hpp>
#include <asio/steady_timer.hpp>

#include <chrono>
#include <cstdint>
#include <memory>
#include <thread>

namespace estafet::modbus {

/// Answers the requests of one client over TCP. The last connection wins: the client can be away
/// without a message to this program, and then it connects again.
class Server {
  public:
    /// Opens the port on all networks of the computer, and answers from now on in its own thread.
    /// The port 0 is a free one. Throws `std::system_error` when this is not possible.
    Server(std::uint16_t port, Registers& registers);
    Server(const Server&) = delete;
    Server(Server&&) = delete;
    Server& operator=(const Server&) = delete;
    Server& operator=(Server&&) = delete;
    /// Closes an open connection immediately.
    ~Server();

    [[nodiscard]] std::uint16_t port() const { return port_; }

    /// Accepts no more connections. An open one stays for this real time, or until the client
    /// closes it. Thus the client can read the last values. Returns when it is closed.
    void stop(std::chrono::milliseconds time_for_the_client);

  private:
    using Socket = asio::ip::tcp::socket;

    [[nodiscard]] asio::awaitable<void> accept();
    [[nodiscard]] asio::awaitable<void> talk(std::shared_ptr<Socket> socket);

    Registers& registers_;
    asio::io_context context_;
    asio::ip::tcp::acceptor acceptor_;
    asio::steady_timer close_timer_{context_};
    std::shared_ptr<Socket> active_;
    std::uint16_t port_;
    // The last member, so that the thread ends before the others go away.
    std::jthread thread_;
};

} // namespace estafet::modbus
