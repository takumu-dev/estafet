#include "run_file.hpp"

#include <estafet/failure.hpp>

#include <nlohmann/json.hpp>
#include <nlohmann/json_fwd.hpp>

#include <expected>
#include <format>
#include <string>
#include <string_view>

namespace estafet::wash {

Result<WashRun> parse_run_file(std::string_view text, const std::string& machine) {
    try {
        const auto file = nlohmann::json::parse(text);
        for (const auto& entry : file.at("machines")) {
            if (entry.at("name") != machine) {
                continue;
            }
            WashRun result{.run = file.at("run"), .durations = {}};
            for (const auto& program : file.at("programs")) {
                if (program.at("machine_type") == entry.at("type")) {
                    result.durations.emplace(program.at("number"), program.at("duration"));
                }
            }
            return result;
        }
    } catch (const nlohmann::json::exception& error) {
        return std::unexpected{Failure{std::format("The run file is not valid: {}", error.what())}};
    }
    return std::unexpected{Failure{std::format("The run has no machine {}.", machine)}};
}

} // namespace estafet::wash
