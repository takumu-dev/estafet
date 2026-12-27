#pragma once

#include "failure.hpp"

#include <span>
#include <string>

namespace estafet::arm {

/// The command line of the program.
struct Options {
    /// The name of the arm in the factory file.
    std::string name;
    /// Use the planned time of the factory file for each move, and no joints.
    bool planned_moves{};
    std::string run_file{"/run/estafet/run.json"};
    std::string clock_address{"world-clock:50052"};
    std::string link_address{"world-link:50051"};

    bool operator==(const Options&) const = default;
};

/// Reads the words after the name of the program.
[[nodiscard]] Result<Options> parse_options(std::span<const std::string> words);

} // namespace estafet::arm
