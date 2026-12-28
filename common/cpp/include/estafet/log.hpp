#pragma once

#include <iosfwd>
#include <mutex>
#include <optional>
#include <string>
#include <string_view>

namespace estafet {

/// The part and the number of an order. They let people find all lines about one part or one order.
/// The part is empty when the program does not know it.
struct LogOrder {
    std::string part;
    int number{};
};

/// Writes one JSON object for each log line, with the name of the program and the run.
class Log {
  public:
    Log(std::ostream& output, std::string program, std::string run);

    void info(std::string_view message, const std::optional<LogOrder>& order = std::nullopt);
    void warning(std::string_view message, const std::optional<LogOrder>& order = std::nullopt);
    void error(std::string_view message);

  private:
    void write(std::string_view level, std::string_view message,
               const std::optional<LogOrder>& order);

    std::ostream& output_;
    std::string program_;
    std::string run_;
    std::mutex mutex_;
};

} // namespace estafet
