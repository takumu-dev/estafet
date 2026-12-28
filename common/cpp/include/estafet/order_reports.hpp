#pragma once

namespace estafet {

/// How many states of an order the scheduler gets from a device that sends them by itself. The
/// clock of the calculated world waits until the scheduler has all of them.
struct OrderReports {
    int number{};
    int count{};

    bool operator==(const OrderReports&) const = default;
};

} // namespace estafet
