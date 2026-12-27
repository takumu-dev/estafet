#pragma once

#include <expected>
#include <string>

namespace estafet::arm {

/// Why the arm could not do something. People read the reason on the web page.
struct Failure {
    std::string reason;

    bool operator==(const Failure&) const = default;
};

template <typename T> using Result = std::expected<T, Failure>;

} // namespace estafet::arm
