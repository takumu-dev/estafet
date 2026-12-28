#pragma once

#include <estafet/log.hpp>
#include <estafet/order_reports.hpp>
#include <estafet/run_clock.hpp>

#include <grpcpp/channel.h>

#include <functional>
#include <memory>
#include <optional>
#include <stop_token>
#include <string>

/// The connection to the clock of the run. See api/clock/clock.proto.
namespace estafet {

/// Opens a connection that tries again each second. The library waits up to 2 minutes after some
/// failures, and the program would then not know the time.
[[nodiscard]] std::shared_ptr<grpc::Channel> open_channel(const std::string& address);

/// Moves the clock with the time of the run until the stop. Connects again when the connection
/// stops.
///
/// The clock of the calculated world stands still until this program confirms the time. The program
/// does this when no work holds its own clock.
void follow_clock(const std::shared_ptr<grpc::Channel>& channel, const std::string& program,
                  RunClock& clock,
                  const std::function<std::optional<OrderReports>()>& take_new_reports, Log& log,
                  const std::stop_token& stop);

} // namespace estafet
