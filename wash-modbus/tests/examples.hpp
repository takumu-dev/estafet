#pragma once

#include <cstdint>
#include <filesystem>
#include <format>
#include <fstream>
#include <ios>
#include <stdexcept>
#include <string>
#include <vector>

namespace estafet::wash::testing {

/// Returns the bytes of a message in api/wash-modbus/examples/.
inline std::vector<std::uint8_t> example(const std::string& name) {
    std::ifstream file{std::filesystem::path{ESTAFET_API_DIR} / "wash-modbus/examples" /
                       (name + ".txt")};
    if (!file) {
        throw std::runtime_error{std::format("There is no example {}.", name)};
    }
    std::vector<std::uint8_t> bytes;
    for (unsigned int byte{}; file >> std::hex >> byte;) {
        bytes.push_back(static_cast<std::uint8_t>(byte));
    }
    return bytes;
}

} // namespace estafet::wash::testing
