#include <estafet/log.hpp>

#include <nlohmann/json.hpp>
#include <nlohmann/json_fwd.hpp>

#include <chrono>
#include <format>
#include <mutex>
#include <optional>
#include <ostream>
#include <string>
#include <string_view>
#include <utility>

namespace estafet {

Log::Log(std::ostream& output, std::string program, std::string run)
    : output_{output}, program_{std::move(program)}, run_{std::move(run)} {}

void Log::info(std::string_view message, const std::optional<LogOrder>& order) {
    write("info", message, order);
}

void Log::warning(std::string_view message, const std::optional<LogOrder>& order) {
    write("warning", message, order);
}

void Log::error(std::string_view message) { write("error", message, std::nullopt); }

void Log::write(std::string_view level, std::string_view message,
                const std::optional<LogOrder>& order) {
    const auto now =
        std::chrono::floor<std::chrono::milliseconds>(std::chrono::system_clock::now());
    // This type keeps the sequence of the fields.
    nlohmann::ordered_json line{
        {"time", std::format("{:%FT%T}+00:00", now)},
        {"level", level},
        {"program", program_},
        {"run", run_},
    };
    if (order) {
        if (!order->part.empty()) {
            line.emplace("part", order->part);
        }
        line.emplace("order", order->number);
    }
    line.emplace("message", message);
    // A text that is not UTF-8 must not stop the program.
    const std::string text =
        line.dump(-1, ' ', false, nlohmann::json::error_handler_t::replace) + '\n';
    const std::scoped_lock lock{mutex_};
    output_ << text << std::flush;
}

} // namespace estafet
