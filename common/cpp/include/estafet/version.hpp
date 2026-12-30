#pragma once

#include <string_view>

namespace estafet {

/// The version of the product as text, for example "0.1.0". All programs in the repository have the
/// same version.
[[nodiscard]] std::string_view product_version() noexcept;

} // namespace estafet
