#include <estafet/text_file.hpp>

#include <estafet/failure.hpp>

#include <expected>
#include <filesystem>
#include <format>
#include <fstream>
#include <iterator>
#include <string>

namespace estafet {

Result<std::string> read_text_file(const std::filesystem::path& path) {
    std::ifstream file{path};
    if (!file) {
        return std::unexpected{
            Failure{std::format("The program cannot read the file {}.", path.string())}};
    }
    return std::string{std::istreambuf_iterator<char>{file}, {}};
}

} // namespace estafet
