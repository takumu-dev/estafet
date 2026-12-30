#pragma once

#include "modbus.hpp"
#include "washes.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <expected>
#include <span>
#include <vector>

namespace estafet::wash {

/// The table of registers in api/wash-modbus/README.md.
class WashRegisters final : public modbus::Registers {
  public:
    explicit WashRegisters(Washes& washes) : washes_{washes} {}

    [[nodiscard]] std::vector<std::uint16_t> input() const override;
    [[nodiscard]] std::vector<std::uint16_t> holding() const override;
    [[nodiscard]] std::expected<void, modbus::Refusal>
    write_holding(std::size_t address, std::span<const std::uint16_t> values) override;

  private:
    /// The order number in two registers, the program and the command.
    using Holding = std::array<std::uint16_t, 4>;

    [[nodiscard]] std::expected<void, modbus::Refusal> do_command(const Holding& request);

    Washes& washes_;
    Holding holding_{};
};

} // namespace estafet::wash
