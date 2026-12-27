#include "options.hpp"

#include "failure.hpp"

#include <expected>
#include <format>
#include <map>
#include <span>
#include <string>
#include <string_view>

namespace estafet::arm {

Result<Options> parse_options(std::span<const std::string> words) {
    Options options;
    const std::map<std::string_view, std::string*> texts{
        {"--run-file", &options.run_file},
        {"--clock-address", &options.clock_address},
        {"--link-address", &options.link_address},
    };
    for (auto word = words.begin(); word != words.end(); ++word) {
        if (*word == "--planned-moves") {
            options.planned_moves = true;
        } else if (const auto text = texts.find(*word); text != texts.end()) {
            if (++word == words.end()) {
                return std::unexpected{
                    Failure{std::format("The option {} needs a value.", text->first)}};
            }
            *text->second = *word;
        } else if (options.name.empty() && !word->starts_with('-')) {
            options.name = *word;
        } else {
            return std::unexpected{Failure{std::format("The option {} is unknown.", *word)}};
        }
    }
    if (options.name.empty()) {
        return std::unexpected{Failure{"The name of the arm is missing."}};
    }
    return options;
}

} // namespace estafet::arm
