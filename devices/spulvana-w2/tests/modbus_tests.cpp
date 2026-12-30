#include "modbus.hpp"

#include <catch2/catch_test_macros.hpp>
#include <catch2/generators/catch_generators.hpp>

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <expected>
#include <optional>
#include <span>
#include <vector>

namespace estafet::modbus {
namespace {

using Bytes = std::vector<std::uint8_t>;

/// Three registers of each type. The value 0xFFFF is not possible.
struct TestRegisters final : Registers {
    [[nodiscard]] std::vector<std::uint16_t> input() const override { return {0x0102, 3, 4}; }

    [[nodiscard]] std::vector<std::uint16_t> holding() const override { return values; }

    [[nodiscard]] std::expected<void, Refusal>
    write_holding(std::size_t address, std::span<const std::uint16_t> new_values) override {
        if (std::ranges::contains(new_values, 0xFFFF)) {
            return std::unexpected{Refusal::server_device_busy};
        }
        std::ranges::copy(new_values, std::span{values}.subspan(address).begin());
        return {};
    }

    std::vector<std::uint16_t> values{5, 6, 7};
};

/// Returns the answer without the header.
[[nodiscard]] Bytes data_of(const Bytes& request, Registers& registers) {
    const Header header{.number = 0x0A0B, .unit = 9, .length = request.size()};
    const Bytes result = answer(header, request, registers);
    REQUIRE(result.size() > Header::size);
    const Bytes start{result.begin(), result.begin() + Header::size};
    CHECK(start == Bytes{0x0A, 0x0B, 0, 0, 0, static_cast<std::uint8_t>(result.size() - 6), 9});
    return {result.begin() + Header::size, result.end()};
}

TEST_CASE("the header has the length of the request") {
    CHECK(read_header(std::array<std::uint8_t, 7>{1, 2, 0, 0, 0, 6, 255}) ==
          Header{.number = 0x0102, .unit = 255, .length = 5});
}

TEST_CASE("a message that is not Modbus TCP has no header") {
    const auto bytes = GENERATE(std::array<std::uint8_t, 7>{'G', 'E', 'T', ' ', '/', ' ', 'H'},
                                std::array<std::uint8_t, 7>{0, 1, 0, 0, 0, 1, 255},
                                std::array<std::uint8_t, 7>{0, 1, 0, 0, 0, 255, 255},
                                std::array<std::uint8_t, 7>{0, 1, 0, 0, 1, 6, 255});

    CHECK(read_header(bytes) == std::nullopt);
}

TEST_CASE("a client can read some of the registers") {
    TestRegisters registers;

    CHECK(data_of({4, 0, 0, 0, 2}, registers) == Bytes{4, 4, 1, 2, 0, 3});
    CHECK(data_of({3, 0, 2, 0, 1}, registers) == Bytes{3, 2, 0, 7});
}

TEST_CASE("a client can write some of the registers") {
    TestRegisters registers;

    CHECK(data_of({16, 0, 1, 0, 2, 4, 0x12, 0x34, 0, 8}, registers) == Bytes{16, 0, 1, 0, 2});

    CHECK(registers.values == std::vector<std::uint16_t>{5, 0x1234, 8});
}

TEST_CASE("a request that is not possible changes nothing and gets the reason") {
    TestRegisters registers;

    // An unknown function.
    CHECK(data_of({6, 0, 0, 0, 1}, registers) == Bytes{0x86, 1});
    // The last register is not in the table.
    CHECK(data_of({4, 0, 2, 0, 2}, registers) == Bytes{0x84, 2});
    CHECK(data_of({16, 0, 2, 0, 2, 4, 0, 1, 0, 1}, registers) == Bytes{0x90, 2});
    // No register, too many registers, too few bytes, too many bytes, and a wrong number of bytes.
    CHECK(data_of({4, 0, 0, 0, 0}, registers) == Bytes{0x84, 3});
    CHECK(data_of({4, 0, 0, 0, 126}, registers) == Bytes{0x84, 3});
    CHECK(data_of({4, 0, 0}, registers) == Bytes{0x84, 3});
    CHECK(data_of({3, 0, 0, 0, 1, 0}, registers) == Bytes{0x83, 3});
    CHECK(data_of({16, 0, 0, 0, 1, 2, 0}, registers) == Bytes{0x90, 3});
    CHECK(data_of({16, 0, 0, 0, 1, 4, 0, 1}, registers) == Bytes{0x90, 3});
    // The device refuses the values.
    CHECK(data_of({16, 0, 0, 0, 1, 2, 0xFF, 0xFF}, registers) == Bytes{0x90, 6});

    CHECK(registers.values == std::vector<std::uint16_t>{5, 6, 7});
}

} // namespace
} // namespace estafet::modbus
