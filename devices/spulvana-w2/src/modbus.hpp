#pragma once

#include <array>
#include <cstddef>
#include <cstdint>
#include <expected>
#include <optional>
#include <span>
#include <vector>

/// The messages of Modbus TCP for a device that has only registers. This module knows no device and
/// no connection.
namespace estafet::modbus {

/// Why a device refuses a request.
enum class Refusal : std::uint8_t {
    illegal_function = 1,
    illegal_data_address = 2,
    illegal_data_value = 3,
    /// The client can send the same request again later.
    server_device_busy = 6,
};

/// The registers of a device. All addresses start at 0.
class Registers {
  public:
    Registers() = default;
    Registers(const Registers&) = delete;
    Registers(Registers&&) = delete;
    Registers& operator=(const Registers&) = delete;
    Registers& operator=(Registers&&) = delete;
    virtual ~Registers() = default;

    /// Returns the values of all input registers at one time. A client can only read them.
    [[nodiscard]] virtual std::vector<std::uint16_t> input() const = 0;

    /// Returns the values of all holding registers at one time.
    [[nodiscard]] virtual std::vector<std::uint16_t> holding() const = 0;

    /// Changes holding registers from this address on. All of them exist. A refusal changes
    /// nothing.
    [[nodiscard]] virtual std::expected<void, Refusal>
    write_holding(std::size_t address, std::span<const std::uint16_t> values) = 0;
};

/// The first bytes of each message.
struct Header {
    static constexpr std::size_t size = 7;

    /// The client selects it, and finds the answer with it.
    std::uint16_t number{};
    std::uint8_t unit{};
    /// How many bytes come after the header.
    std::size_t length{};

    bool operator==(const Header&) const = default;
};

/// Reads the header of a message, or returns nothing when it is not Modbus TCP.
[[nodiscard]] std::optional<Header> read_header(std::span<const std::uint8_t, Header::size> bytes);

/// Does a request, and returns the full answer with its header.
[[nodiscard]] std::vector<std::uint8_t>
answer(const Header& header, std::span<const std::uint8_t> request, Registers& registers);

} // namespace estafet::modbus
