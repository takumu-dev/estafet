#pragma once

#include "mover.hpp"
#include <estafet/failure.hpp>

#include <filesystem>
#include <string>
#include <string_view>

namespace estafet::arm {

/// What one arm needs from the run file. See api/run-file/run.schema.json.
struct ArmRun {
    std::string run;
    // The ROS 2 namespace of the arm, for example "/arm_1".
    std::string address;
    double planned_arm_move{};
    ArmBase arm;
    Places places;
};

/// Checks the text of a run file, and returns the data of the arm with this name.
[[nodiscard]] Result<ArmRun> parse_run_file(std::string_view text, const std::string& arm);

/// Reads and checks a run file.
[[nodiscard]] Result<ArmRun> read_run_file(const std::filesystem::path& path,
                                           const std::string& arm);

} // namespace estafet::arm
