#include <estafet/version.hpp>

#include <string_view>

namespace estafet {

std::string_view product_version() noexcept { return ESTAFET_VERSION; }

} // namespace estafet
