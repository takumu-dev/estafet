#pragma once

#include <estafet/failure.hpp>

#include <filesystem>
#include <string>

namespace estafet {

/// Reads all text of a file.
[[nodiscard]] Result<std::string> read_text_file(const std::filesystem::path& path);

} // namespace estafet
