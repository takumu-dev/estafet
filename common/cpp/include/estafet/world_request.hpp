#pragma once

#include <estafet/failure.hpp>

#include <grpcpp/client_context.h>
#include <grpcpp/support/status.h>

#include <chrono>
#include <expected>
#include <format>
#include <stop_token>

/// The questions to the world program. See api/world/world.proto.
namespace estafet {

/// The longest time for an answer of the world program, in real time.
inline constexpr std::chrono::duration<double> world_answer_limit{10.0};

/// Asks the world program one question. A stop or the time limit ends the wait for the answer.
template <typename Response, typename Stub, typename Request>
[[nodiscard]] Result<Response>
ask_world(Stub& stub, grpc::Status (Stub::*method)(grpc::ClientContext*, const Request&, Response*),
          const Request& request, std::chrono::duration<double> limit,
          const std::stop_token& stop) {
    grpc::ClientContext context;
    context.set_deadline(std::chrono::system_clock::now() +
                         std::chrono::duration_cast<std::chrono::system_clock::duration>(limit));
    const std::stop_callback cancel{stop, [&context] { context.TryCancel(); }};
    Response response;
    const grpc::Status status = (stub.*method)(&context, request, &response);
    if (!status.ok()) {
        return std::unexpected{Failure{
            std::format("The world program did not do a request: {}", status.error_message()),
        }};
    }
    return response;
}

} // namespace estafet
