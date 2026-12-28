#include "wash_registers.hpp"

#include "examples.hpp"
#include "fakes.hpp"
#include "modbus.hpp"
#include "washes.hpp"

#include <catch2/catch_test_macros.hpp>
#include <catch2/generators/catch_generators.hpp>

#include <array>
#include <chrono>
#include <cstddef>
#include <cstdint>
#include <expected>
#include <span>
#include <string>
#include <vector>

// The wash obeys api/wash-modbus/README.md.
namespace estafet::wash {
namespace {

using testing::example;
using testing::TestWash;

/// Sends a full message to the registers, and returns the full answer.
[[nodiscard]] std::vector<std::uint8_t> ask(WashRegisters& registers,
                                            const std::vector<std::uint8_t>& message) {
    const std::span bytes{message};
    const modbus::Header header =
        modbus::read_header(bytes.first<modbus::Header::size>()).value_or(modbus::Header{});
    const auto request = bytes.subspan(modbus::Header::size);
    REQUIRE(request.size() == header.length);
    return modbus::answer(header, request, registers);
}

TEST_CASE("the messages of an order are the same as in the examples") {
    TestWash wash;
    WashRegisters registers{wash.washes};

    CHECK(ask(registers, example("read-state")) == example("ready"));
    CHECK(ask(registers, example("start")) == example("started"));
    CHECK(ask(registers, example("read-state")) == example("running"));
    wash.end_order_at(280.0);
    CHECK(ask(registers, example("read-state")) == example("done"));
}

TEST_CASE("the messages of a failed order are the same as in the examples") {
    TestWash wash;
    WashRegisters registers{wash.washes};
    REQUIRE(ask(registers, example("start")) == example("started"));

    wash.washes.stop(std::chrono::seconds{0});

    CHECK(ask(registers, example("read-state")) == example("failed"));
}

TEST_CASE("the messages of a refused order are the same as in the examples") {
    TestWash wash;
    WashRegisters registers{wash.washes};
    std::string refusal;
    SECTION("the wash is busy") {
        REQUIRE(wash.washes.start({.number = 70000, .program = 4}));
        refusal = "refused-busy";
    }
    SECTION("there is no part") {
        wash.place.part_name = "";
        refusal = "refused-no-part";
    }

    CHECK(ask(registers, example("start")) == example("started"));
    CHECK(ask(registers, example("read-state")) == example(refusal));
}

TEST_CASE("the message for an unknown program is the same as in the example") {
    TestWash wash;
    WashRegisters registers{wash.washes};
    constexpr std::size_t low_byte_of_program = 18;
    auto start = example("start");
    start.at(low_byte_of_program) = 9;

    CHECK(ask(registers, start) == example("started"));
    CHECK(ask(registers, example("read-state")) == example("refused-unknown-program"));
}

TEST_CASE("a wash that cannot decide says that the client can try again") {
    TestWash wash;
    wash.place.is_away = true;
    WashRegisters registers{wash.washes};

    CHECK(ask(registers, example("start")) == example("not-now"));
    CHECK(registers.holding() == std::vector<std::uint16_t>{0, 0, 0, 0});
}

TEST_CASE("the wash sets the command back, and keeps the other registers") {
    TestWash wash;
    WashRegisters registers{wash.washes};

    REQUIRE(registers.write_holding(0, std::array<std::uint16_t, 3>{1, 2, 4}));
    CHECK(wash.washes.status() == WashStatus{});
    REQUIRE(registers.write_holding(3, std::array<std::uint16_t, 1>{1}));

    CHECK(registers.holding() == std::vector<std::uint16_t>{1, 2, 4, 0});
    CHECK(wash.washes.status().order == 65538);
}

TEST_CASE("the remaining time is rounded up") {
    TestWash wash;
    const WashRegisters registers{wash.washes};
    REQUIRE(wash.washes.start({.number = 7, .program = 4}));

    wash.end_order_at(279.9);
    CHECK(registers.input().at(1) == 1);
}

TEST_CASE("a very long time shows as the largest number") {
    TestWash wash;
    wash.place.extra_seconds = 1e9;
    const WashRegisters registers{wash.washes};
    REQUIRE(wash.washes.start({.number = 7, .program = 4}));

    CHECK(registers.input().at(1) == 65535);
}

TEST_CASE("a wrong command or order number is not possible") {
    TestWash wash;
    WashRegisters registers{wash.washes};
    const auto values =
        GENERATE(std::array<std::uint16_t, 4>{0, 7, 4, 2}, std::array<std::uint16_t, 4>{0, 0, 4, 1},
                 std::array<std::uint16_t, 4>{0x8000, 0, 4, 1});

    CHECK(registers.write_holding(0, values) ==
          std::unexpected{modbus::Refusal::illegal_data_value});
    CHECK(registers.holding() == std::vector<std::uint16_t>{0, 0, 0, 0});
    CHECK(wash.place.started.empty());
}

} // namespace
} // namespace estafet::wash
