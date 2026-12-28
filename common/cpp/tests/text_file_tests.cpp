#include <estafet/text_file.hpp>

#include <estafet/failure.hpp>
#include <estafet/version.hpp>

#include <catch2/catch_test_macros.hpp>

#include <format>
#include <string>

namespace estafet {
namespace {

TEST_CASE("a text file gives all its text") {
    const Result<std::string> text = read_text_file(ESTAFET_VERSION_FILE);

    REQUIRE(text);
    CHECK(*text == std::format("{}\n", product_version()));
}

TEST_CASE("a file that is not there is a failure") {
    CHECK(read_text_file("no-file.json").error() ==
          Failure{"The program cannot read the file no-file.json."});
}

} // namespace
} // namespace estafet
