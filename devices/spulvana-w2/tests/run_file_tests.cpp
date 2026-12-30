#include "run_file.hpp"

#include <estafet/failure.hpp>
#include <estafet/text_file.hpp>

#include <catch2/catch_test_macros.hpp>

#include <string>

namespace estafet::wash {
namespace {

TEST_CASE("a machine gets the programs of its type from the run file") {
    const Result<std::string> text = read_text_file(ESTAFET_API_DIR "/run-file/example.json");
    REQUIRE(text);

    CHECK(parse_run_file(*text, "inspection-1") ==
          WashRun{.run = "20261226-120000-example", .durations = {{1, 20.0}}});
    CHECK(parse_run_file(*text, "wash-9").error() == Failure{"The run has no machine wash-9."});
}

TEST_CASE("the programs of a different type are not for this machine") {
    CHECK(parse_run_file(R"({
              "run": "run-1",
              "machines": [{"name": "wash-1", "type": "wash"}],
              "programs": [
                {"machine_type": "cnc", "number": 1, "duration": 30},
                {"machine_type": "wash", "number": 1, "duration": 360},
                {"machine_type": "wash", "number": 4, "duration": 180.5}
              ]
          })",
                         "wash-1") ==
          WashRun{.run = "run-1", .durations = {{1, 360.0}, {4, 180.5}}});
}

TEST_CASE("a run file with missing or wrong data is a failure") {
    CHECK_FALSE(parse_run_file("{", "wash-1"));
    CHECK_FALSE(parse_run_file("{}", "wash-1"));
    CHECK_FALSE(parse_run_file(R"({"machines": [{"name": "wash-1"}]})", "wash-1"));
}

} // namespace
} // namespace estafet::wash
