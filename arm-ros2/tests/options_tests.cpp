#include "options.hpp"

#include "failure.hpp"

#include <catch2/catch_test_macros.hpp>

#include <string>
#include <vector>

namespace estafet::arm {
namespace {

Result<Options> parse(const std::vector<std::string>& words) { return parse_options(words); }

TEST_CASE("only the name of the arm is necessary") {
    CHECK(parse({"arm-1"}) == Options{.name = "arm-1"});
}

TEST_CASE("each option changes its value") {
    CHECK(parse({"arm-1", "--planned-moves", "--run-file", "run.json", "--clock-address", "a:1",
                 "--link-address", "b:2"}) == Options{.name = "arm-1",
                                                      .planned_moves = true,
                                                      .run_file = "run.json",
                                                      .clock_address = "a:1",
                                                      .link_address = "b:2"});
}

TEST_CASE("a wrong command line is a failure") {
    CHECK(parse({}).error() == Failure{"The name of the arm is missing."});
    CHECK(parse({"arm-1", "--fast"}).error() == Failure{"The option --fast is unknown."});
    CHECK(parse({"arm-1", "arm-2"}).error() == Failure{"The option arm-2 is unknown."});
    CHECK(parse({"arm-1", "--run-file"}).error() ==
          Failure{"The option --run-file needs a value."});
}

} // namespace
} // namespace estafet::arm
