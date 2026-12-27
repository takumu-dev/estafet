#pragma once

#include "clock_link.hpp"

#include <grpcpp/security/server_credentials.h>
#include <grpcpp/server.h>
#include <grpcpp/server_builder.h>

#include <chrono>
#include <format>
#include <initializer_list>
#include <memory>

namespace estafet::arm::testing {

/// A gRPC server on this computer, and a connection to it.
class Server {
  public:
    Server(std::initializer_list<grpc::Service*> services) {
        grpc::ServerBuilder builder;
        builder.AddListeningPort("127.0.0.1:0", grpc::InsecureServerCredentials(), &port_);
        for (grpc::Service* service : services) {
            builder.RegisterService(service);
        }
        server_ = builder.BuildAndStart();
    }

    Server(const Server&) = delete;
    Server(Server&&) = delete;
    Server& operator=(const Server&) = delete;
    Server& operator=(Server&&) = delete;

    ~Server() { server_->Shutdown(std::chrono::system_clock::now()); }

    [[nodiscard]] std::shared_ptr<grpc::Channel> channel() const {
        return open_channel(std::format("127.0.0.1:{}", port_));
    }

  private:
    int port_{};
    std::unique_ptr<grpc::Server> server_;
};

} // namespace estafet::arm::testing
