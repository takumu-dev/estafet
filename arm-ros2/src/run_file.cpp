#include "run_file.hpp"

#include "mover.hpp"
#include <estafet/failure.hpp>
#include <estafet/text_file.hpp>

#include <nlohmann/json.hpp>
#include <nlohmann/json_fwd.hpp>

#include <expected>
#include <filesystem>
#include <format>
#include <string>
#include <string_view>

namespace estafet::arm {

Result<ArmRun> parse_run_file(std::string_view text, const std::string& arm) {
    try {
        const auto file = nlohmann::json::parse(text);
        for (const auto& entry : file.at("arms")) {
            if (entry.at("name") != arm) {
                continue;
            }
            ArmRun result{
                .run = file.at("run"),
                .address = entry.at("address"),
                .planned_arm_move = file.at("planned_arm_move"),
                .arm = {.name = arm, .x = entry.at("x"), .y = entry.at("y")},
                .places = {},
            };
            for (const auto& place : file.at("places")) {
                if (place.at("area") == entry.at("area")) {
                    result.places.emplace(place.at("name"), Place{
                                                                .x = place.at("x"),
                                                                .y = place.at("y"),
                                                                .z = place.at("z"),
                                                                .turn = place.at("turn"),
                                                            });
                }
            }
            return result;
        }
    } catch (const nlohmann::json::exception& error) {
        return std::unexpected{Failure{std::format("The run file is not valid: {}", error.what())}};
    }
    return std::unexpected{Failure{std::format("The run has no arm {}.", arm)}};
}

Result<ArmRun> read_run_file(const std::filesystem::path& path, const std::string& arm) {
    return read_text_file(path).and_then(
        [&arm](const std::string& text) { return parse_run_file(text, arm); });
}

} // namespace estafet::arm
