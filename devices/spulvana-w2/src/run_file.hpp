#pragma once

#include "washes.hpp"
#include <estafet/failure.hpp>

#include <string>
#include <string_view>

namespace estafet::wash {

/// What one wash needs from the run file. See api/run-file/run.schema.json.
struct WashRun {
    std::string run;
    Washes::Durations durations;

    bool operator==(const WashRun&) const = default;
};

/// Checks the text of a run file, and returns the data of the machine with this name.
[[nodiscard]] Result<WashRun> parse_run_file(std::string_view text, const std::string& machine);

} // namespace estafet::wash
