#pragma once

#include <estafet/failure.hpp>

#include <map>
#include <span>
#include <string>
#include <string_view>

namespace estafet {

/// The command line that all device programs have.
struct Options {
    /// The name of the device in the factory file.
    std::string name;
    std::string run_file{"/run/estafet/run.json"};
    std::string clock_address{"world-clock:50052"};
    std::string link_address{"world-link:50051"};

    bool operator==(const Options&) const = default;
};

/// The options without a value that only one program has. Each one that is there becomes true.
using Switches = std::map<std::string_view, bool*>;

/// Reads the words after the name of the program.
[[nodiscard]] Result<Options> parse_options(std::span<const std::string> words,
                                            const Switches& switches = {});

} // namespace estafet
