#include "planned_mover.hpp"

#include "orders.hpp"
#include <estafet/failure.hpp>
#include <estafet/run_clock.hpp>

#include <expected>
#include <format>
#include <stop_token>
#include <string>

namespace estafet::arm {

PlannedMover::PlannedMover(PlacesLink& link, double seconds) : link_{&link}, seconds_{seconds} {}

Result<void> PlannedMover::move(const MoveOrder& order, ClockHold& hold,
                                const std::stop_token& stop) {
    const Result<std::string> part = link_->part_in(order.origin, stop);
    if (!part) {
        return std::unexpected{part.error()};
    }
    if (*part != order.part) {
        return std::unexpected{
            Failure{std::format("The part {} is not in the place {}.", order.part, order.origin)}};
    }
    if (!hold.sleep(seconds_, stop)) {
        return std::unexpected{Failure{"The arm stopped."}};
    }
    return link_->put_part(order.part, order.target, stop);
}

} // namespace estafet::arm
