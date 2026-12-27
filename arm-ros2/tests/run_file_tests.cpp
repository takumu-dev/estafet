#include "run_file.hpp"

#include "failure.hpp"
#include "mover.hpp"

#include <catch2/catch_test_macros.hpp>

namespace estafet::arm {
namespace {

TEST_CASE("the arm gets its data and the places of its area from the run file") {
    const Result<ArmRun> run = read_run_file(ESTAFET_API_DIR "/run-file/example.json", "arm-2");

    REQUIRE(run);
    CHECK(run->run == "20261226-120000-example");
    CHECK(run->address == "http://arm-2:50051");
    CHECK(run->planned_arm_move == 17.0);
    CHECK(run->arm.name == "arm-2");
    CHECK(run->arm.x == 4.0);
    CHECK(run->places.size() == 3);
    CHECK(run->places.at("waiting-1") == Place{.x = 3.925, .y = 0.55, .z = 0.45, .turn = 1.5708});
}

TEST_CASE("an arm that is not in the run file is a failure") {
    CHECK(read_run_file(ESTAFET_API_DIR "/run-file/example.json", "arm-9").error() ==
          Failure{"The run has no arm arm-9."});
}

TEST_CASE("a file that is not there is a failure") {
    CHECK(read_run_file("no-file.json", "arm-1").error() ==
          Failure{"The program cannot read the file no-file.json."});
}

TEST_CASE("a run file with missing or wrong data is a failure") {
    CHECK_FALSE(parse_run_file("{", "arm-1"));
    CHECK_FALSE(parse_run_file("{}", "arm-1"));
    CHECK_FALSE(parse_run_file(R"({"arms": [{"name": "arm-1", "x": "far"}]})", "arm-1"));
}

} // namespace
} // namespace estafet::arm
