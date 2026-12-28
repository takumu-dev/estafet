#include "modbus.hpp"

#include <cstddef>
#include <cstdint>
#include <expected>
#include <optional>
#include <span>
#include <utility>
#include <vector>

namespace estafet::modbus {
namespace {

using Bytes = std::vector<std::uint8_t>;

constexpr std::uint8_t read_holding_registers = 3;
constexpr std::uint8_t read_input_registers = 4;
constexpr std::uint8_t write_multiple_registers = 16;
// An answer with this bit in its function is a refusal.
constexpr std::uint8_t refusal_bit = 0x80;

// The function and its data have a maximum of 253 bytes, and the header counts the unit too.
constexpr std::size_t max_length = 253;
constexpr std::size_t max_registers_to_read = 125;
constexpr std::size_t max_registers_to_write = 123;

/// Returns the number with 16 bits that starts at this byte.
[[nodiscard]] std::uint16_t number_at(std::span<const std::uint8_t> bytes, std::size_t start) {
    const auto pair = bytes.subspan(start, 2);
    return static_cast<std::uint16_t>((std::uint32_t{pair.front()} << 8U) | pair.back());
}

void append(Bytes& bytes, std::uint16_t number) {
    bytes.push_back(static_cast<std::uint8_t>(number >> 8U));
    bytes.push_back(static_cast<std::uint8_t>(number & 0xFFU));
}

/// Some registers one after the other.
struct Range {
    std::size_t address{};
    std::size_t count{};

    [[nodiscard]] bool is_in(std::size_t size) const { return address + count <= size; }
};

/// Reads the range after the function. All requests of this module have one there.
[[nodiscard]] std::expected<Range, Refusal> range_of(std::span<const std::uint8_t> request,
                                                     std::size_t max_count) {
    if (request.size() < 5) {
        return std::unexpected{Refusal::illegal_data_value};
    }
    const Range range{.address = number_at(request, 1), .count = number_at(request, 3)};
    if (range.count == 0 || range.count > max_count) {
        return std::unexpected{Refusal::illegal_data_value};
    }
    return range;
}

[[nodiscard]] std::expected<Bytes, Refusal> read(std::span<const std::uint8_t> request,
                                                 const std::vector<std::uint16_t>& registers) {
    const auto range = range_of(request, max_registers_to_read);
    if (!range) {
        return std::unexpected{range.error()};
    }
    if (request.size() != 5) {
        return std::unexpected{Refusal::illegal_data_value};
    }
    if (!range->is_in(registers.size())) {
        return std::unexpected{Refusal::illegal_data_address};
    }
    Bytes result{request.front(), static_cast<std::uint8_t>(range->count * 2)};
    for (const std::uint16_t value : std::span{registers}.subspan(range->address, range->count)) {
        append(result, value);
    }
    return result;
}

[[nodiscard]] std::expected<Bytes, Refusal> write(std::span<const std::uint8_t> request,
                                                  Registers& registers) {
    constexpr std::size_t start_of_values = 6;
    const auto range = range_of(request, max_registers_to_write);
    if (!range) {
        return std::unexpected{range.error()};
    }
    if (request.size() != start_of_values + (range->count * 2) ||
        request.subspan(start_of_values - 1).front() != range->count * 2) {
        return std::unexpected{Refusal::illegal_data_value};
    }
    if (!range->is_in(registers.holding().size())) {
        return std::unexpected{Refusal::illegal_data_address};
    }
    std::vector<std::uint16_t> values;
    values.reserve(range->count);
    for (std::size_t index = 0; index < range->count; ++index) {
        values.push_back(number_at(request, start_of_values + (index * 2)));
    }
    return registers.write_holding(range->address, values).transform([&] {
        const auto start = request.first(5);
        return Bytes{start.begin(), start.end()};
    });
}

[[nodiscard]] std::expected<Bytes, Refusal> do_request(std::span<const std::uint8_t> request,
                                                       Registers& registers) {
    switch (request.front()) {
    case read_holding_registers:
        return read(request, registers.holding());
    case read_input_registers:
        return read(request, registers.input());
    case write_multiple_registers:
        return write(request, registers);
    default:
        return std::unexpected{Refusal::illegal_function};
    }
}

} // namespace

std::optional<Header> read_header(std::span<const std::uint8_t, Header::size> bytes) {
    const std::size_t length = number_at(bytes, 4);
    // Modbus TCP has the protocol number 0. A request has a minimum of one byte, its function.
    if (number_at(bytes, 2) != 0 || length < 2 || length > max_length + 1) {
        return std::nullopt;
    }
    return Header{.number = number_at(bytes, 0), .unit = bytes.back(), .length = length - 1};
}

std::vector<std::uint8_t> answer(const Header& header, std::span<const std::uint8_t> request,
                                 Registers& registers) {
    const Bytes data = do_request(request, registers)
                           .or_else([&](Refusal refusal) {
                               return std::expected<Bytes, Refusal>{Bytes{
                                   static_cast<std::uint8_t>(request.front() | refusal_bit),
                                   std::to_underlying(refusal),
                               }};
                           })
                           .value();
    Bytes result;
    result.reserve(Header::size + data.size());
    append(result, header.number);
    append(result, 0);
    append(result, static_cast<std::uint16_t>(data.size() + 1));
    result.push_back(header.unit);
    result.append_range(data);
    return result;
}

} // namespace estafet::modbus
