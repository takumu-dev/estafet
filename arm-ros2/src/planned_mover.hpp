#pragma once

#include "orders.hpp"
#include <estafet/failure.hpp>
#include <estafet/run_clock.hpp>

#include <stop_token>
#include <string>

namespace estafet::arm {

/// The places of the calculated world, which has no joints and no fingers.
class PlacesLink {
  public:
    PlacesLink() = default;
    PlacesLink(const PlacesLink&) = delete;
    PlacesLink(PlacesLink&&) = delete;
    PlacesLink& operator=(const PlacesLink&) = delete;
    PlacesLink& operator=(PlacesLink&&) = delete;
    virtual ~PlacesLink() = default;

    /// Returns the name of the part in a place. It is empty when there is no part.
    [[nodiscard]] virtual Result<std::string> part_in(const std::string& place,
                                                      const std::stop_token& stop) = 0;

    /// Puts a part into a place immediately.
    [[nodiscard]] virtual Result<void> put_part(const std::string& part, const std::string& place,
                                                const std::stop_token& stop) = 0;
};

/// Moves each part in exactly the planned time of the factory file.
class PlannedMover {
  public:
    PlannedMover(PlacesLink& link, double seconds);

    /// Does one order. It has no phases.
    [[nodiscard]] Result<void> move(const MoveOrder& order, ClockHold& hold,
                                    const std::stop_token& stop);

  private:
    PlacesLink* link_;
    double seconds_;
};

} // namespace estafet::arm
