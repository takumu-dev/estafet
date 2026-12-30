#include <estafet/version.hpp>

#include <catch2/catch_test_macros.hpp>

#include <fstream>
#include <string>

TEST_CASE("the version is the text of the version file") {
    std::ifstream file{ESTAFET_VERSION_FILE};
    std::string expected;
    REQUIRE(std::getline(file, expected));

    CHECK(estafet::product_version() == expected);
}
