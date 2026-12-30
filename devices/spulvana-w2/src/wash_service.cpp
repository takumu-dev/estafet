#include "wash_service.hpp"

#include "washes.hpp"

#include <cstdint>

namespace estafet::wash {

WashService::WashService(std::uint16_t port, Washes& washes)
    : washes_{washes}, registers_{washes}, server_{port, registers_} {}

void WashService::stop(StopLimits limits) {
    washes_.stop(limits.order);
    server_.stop(limits.last_state);
}

} // namespace estafet::wash
