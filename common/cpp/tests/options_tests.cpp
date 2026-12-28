#include <estafet/options.hpp>

#include <estafet/failure.hpp>

#include <catch2/catch_test_macros.hpp>

#include <string>
#include <vector>

namespace estafet {
namespace {

Result<Options> parse(const std::vector<std::string>& words) { return parse_options(words); }

TEST_CASE("only the name of the device is necessary") {
    CHECK(parse({"arm-1"}) == Options{.name = "arm-1"});
}

TEST_CASE("each option changes its value") {
    CHECK(parse({"arm-1", "--run-file", "run.json", "--clock-address", "a:1", "--link-address",
                 "b:2"}) == Options{.name = "arm-1",
                                    .run_file = "run.json",
                                    .clock_address = "a:1",
                                    .link_address = "b:2"});
}

TEST_CASE("a program can have its own switches") {
    bool is_fast = false;
    bool is_loud = false;
    const std::vector<std::string> words{"arm-1", "--fast"};

    CHECK(parse_options(words, {{"--fast", &is_fast}, {"--loud", &is_loud}}) ==
          Options{.name = "arm-1"});
    CHECK(is_fast);
    CHECK_FALSE(is_loud);
}

TEST_CASE("a wrong command line is a failure") {
    CHECK(parse({}).error() == Failure{"The name of the device is missing."});
    CHECK(parse({"arm-1", "--fast"}).error() == Failure{"The option --fast is unknown."});
    CHECK(parse({"arm-1", "arm-2"}).error() == Failure{"The option arm-2 is unknown."});
    CHECK(parse({"arm-1", "--run-file"}).error() ==
          Failure{"The option --run-file needs a value."});
}

} // namespace
} // namespace estafet
