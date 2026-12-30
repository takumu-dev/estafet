#include "wash_registers.hpp"

#include "modbus.hpp"
#include "washes.hpp"

#include <algorithm>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <expected>
#include <limits>
#include <span>
#include <utility>
#include <vector>

namespace estafet::wash {
namespace {

constexpr std::uint16_t no_command = 0;
constexpr std::uint16_t start_command = 1;

/// Returns whole seconds, so that only the end is 0.
[[nodiscard]] std::uint16_t rounded_up(double seconds) {
    constexpr double max = std::numeric_limits<std::uint16_t>::max();
    return static_cast<std::uint16_t>(std::min(std::ceil(seconds), max));
}

} // namespace

std::vector<std::uint16_t> WashRegisters::input() const {
    const WashStatus status = washes_.status();
    const auto order = static_cast<std::uint32_t>(status.order);
    return {
        std::to_underlying(status.state),         rounded_up(status.remaining_seconds),
        static_cast<std::uint16_t>(order >> 16U), static_cast<std::uint16_t>(order & 0xFFFFU),
        std::to_underlying(status.last_refusal),
    };
}

std::vector<std::uint16_t> WashRegisters::holding() const {
    return {holding_.begin(), holding_.end()};
}

std::expected<void, modbus::Refusal>
WashRegisters::write_holding(std::size_t address, std::span<const std::uint16_t> values) {
    Holding request = holding_;
    std::ranges::copy(values, std::span{request}.subspan(address).begin());
    return do_command(request).transform([&] {
        holding_ = request;
        holding_.back() = no_command;
    });
}

std::expected<void, modbus::Refusal> WashRegisters::do_command(const Holding& request) {
    const auto [high, low, program, command] = request;
    if (command == no_command) {
        return {};
    }
    const std::uint32_t number = (std::uint32_t{high} << 16U) | low;
    if (command != start_command || number == 0 ||
        std::cmp_greater(number, std::numeric_limits<int>::max())) {
        return std::unexpected{modbus::Refusal::illegal_data_value};
    }
    return washes_.start({.number = static_cast<int>(number), .program = program})
        .transform_error([](const auto&) { return modbus::Refusal::server_device_busy; });
}

} // namespace estafet::wash
