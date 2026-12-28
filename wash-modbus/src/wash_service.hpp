#pragma once

#include "modbus_server.hpp"
#include "wash_registers.hpp"
#include "washes.hpp"

#include <chrono>
#include <cstdint>

namespace estafet::wash {

/// How long the parts of a stop can take, in real time.
struct StopLimits {
    /// The active order can continue for this time.
    std::chrono::milliseconds order{std::chrono::seconds{30}};
    /// An open connection stays for this time after the last order, so that the scheduler gets the
    /// last state.
    std::chrono::milliseconds last_state{std::chrono::seconds{3}};
};

/// A wash behind its port for Modbus TCP.
class WashService {
  public:
    /// Throws `std::system_error` when it cannot open the port.
    WashService(std::uint16_t port, Washes& washes);

    [[nodiscard]] const modbus::Server& server() const { return server_; }

    /// Ends the active order, and then the connection. The scheduler can thus read the end of the
    /// order.
    void stop(StopLimits limits = {});

  private:
    Washes& washes_;
    WashRegisters registers_;
    modbus::Server server_;
};

} // namespace estafet::wash
