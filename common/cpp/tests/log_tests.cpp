#include <estafet/log.hpp>

#include <catch2/catch_test_macros.hpp>
#include <nlohmann/json.hpp>
#include <nlohmann/json_fwd.hpp>

#include <sstream>

namespace estafet {
namespace {

TEST_CASE("each log line is one JSON object with the program, the run, the part and the order") {
    std::ostringstream output;
    Log log{output, "arm-1", "run-1"};

    log.info("The order is done.", LogOrder{.part = "B1", .number = 7});

    auto line = nlohmann::json::parse(output.str());
    CHECK(line.at("time").get<std::string>().size() == 29);
    line.erase("time");
    CHECK(line == nlohmann::json{{"level", "info"},
                                 {"program", "arm-1"},
                                 {"run", "run-1"},
                                 {"part", "B1"},
                                 {"order", 7},
                                 {"message", "The order is done."}});
}

TEST_CASE("a warning has no part and no order") {
    std::ostringstream output;
    Log log{output, "arm-1", "run-1"};

    log.warning("Line 1\nline 2");

    const auto line = nlohmann::json::parse(output.str());
    CHECK(line.at("level") == "warning");
    CHECK_FALSE(line.contains("part"));
    CHECK(output.str().find('\n') == output.str().size() - 1);
}

TEST_CASE("a warning about an order with an unknown part has only its number") {
    std::ostringstream output;
    Log log{output, "wash-1", "run-1"};

    log.warning("The world is away.", LogOrder{.part = "", .number = 7});

    const auto line = nlohmann::json::parse(output.str());
    CHECK(line.at("order") == 7);
    CHECK_FALSE(line.contains("part"));
}

} // namespace
} // namespace estafet
