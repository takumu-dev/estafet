#include <estafet/clock_link.hpp>

#include <estafet/clock.grpc.pb.h>
#include <estafet/clock.pb.h>
#include <estafet/log.hpp>
#include <estafet/order_reports.hpp>
#include <estafet/run_clock.hpp>
#include <estafet/testing/server.hpp>

#include <catch2/catch_test_macros.hpp>
#include <grpcpp/server_context.h>
#include <grpcpp/support/status.h>
#include <grpcpp/support/sync_stream.h>

#include <chrono>
#include <cstddef>
#include <mutex>
#include <optional>
#include <sstream>
#include <stop_token>
#include <string>
#include <thread>
#include <utility>
#include <vector>

// The arm program uses api/clock/clock.proto correctly.
namespace estafet {
namespace {

/// The clock of a world program with fixed times. It writes down each message.
struct FakeClock final : clock::v1::Clock::Service {
    using Stream = grpc::ServerReaderWriter<clock::v1::FollowResponse, clock::v1::FollowRequest>;

    /// The times that each connection gets.
    FakeClock(std::vector<std::vector<double>> connection_times, bool needs_confirmation)
        : times{std::move(connection_times)}, must_confirm{needs_confirmation} {}

    grpc::Status Follow(grpc::ServerContext* context, Stream* stream) override {
        read(*stream);
        const std::size_t connection = connections++;
        if (connection >= times.size()) {
            while (!context->IsCancelled()) {
                std::this_thread::sleep_for(std::chrono::milliseconds{1});
            }
            return grpc::Status::OK;
        }
        for (const double time : times.at(connection)) {
            clock::v1::FollowResponse response;
            response.set_time(time);
            response.set_must_confirm(must_confirm);
            stream->Write(response);
            if (must_confirm && connections != lost_connection) {
                read(*stream);
            }
        }
        return grpc::Status::OK;
    }

    [[nodiscard]] std::vector<std::string> messages() const {
        const std::scoped_lock lock{mutex};
        return seen;
    }

    // The number of the connection that ends without a wait for the confirmation.
    std::size_t lost_connection{};

    void read(Stream& stream) {
        clock::v1::FollowRequest message;
        if (stream.Read(&message)) {
            const std::scoped_lock lock{mutex};
            seen.push_back(message.ShortDebugString());
        }
    }

    std::vector<std::vector<double>> times;
    bool must_confirm;
    std::size_t connections{};
    mutable std::mutex mutex;
    std::vector<std::string> seen;
};

/// A program that follows the clock.
struct Follower {
    explicit Follower(const FakeClock& clock_world) : world{&clock_world} {}

    void start(const testing::Server& server) {
        thread = std::jthread{[this, channel = server.channel()](const std::stop_token& stop) {
            follow_clock(
                channel, "arm-1", clock, [this] { return std::exchange(reports, std::nullopt); },
                log, stop);
        }};
    }

    /// Returns the messages when the world has this many.
    [[nodiscard]] std::vector<std::string> messages(std::size_t count) const {
        while (world->messages().size() < count) {
            std::this_thread::sleep_for(std::chrono::milliseconds{1});
        }
        return world->messages();
    }

    RunClock clock;
    std::optional<OrderReports> reports;
    std::ostringstream output;
    Log log{output, "arm-1", "run-1"};
    const FakeClock* world;
    std::jthread thread;
};

TEST_CASE("the clock continues after the connection stops") {
    FakeClock world{{{1.0}, {2.0}}, false};
    const testing::Server server{&world};
    Follower program{world};
    program.start(server);

    CHECK(program.clock.wait_until(2.0, {}));
}

TEST_CASE("a program confirms a time when its work ended") {
    FakeClock world{{{1.0, 1.5}}, true};
    const testing::Server server{&world};
    Follower program{world};
    program.reports = OrderReports{.number = 7, .count = 2};
    {
        const ClockHold hold = program.clock.hold();
        program.start(server);
        REQUIRE(program.clock.wait_until(1.0, {}));
        std::this_thread::sleep_for(std::chrono::milliseconds{50});
        CHECK(program.clock.now() == 1.0);
    }

    CHECK(program.messages(3) ==
          std::vector<std::string>{R"(join { program: "arm-1" })",
                                   "confirmation { worked: true reports { order: 7 count: 2 } }",
                                   "confirmation { }"});
}

TEST_CASE("a program confirms its work again after a lost connection") {
    FakeClock world{{{1.0}, {1.0, 1.5}}, true};
    world.lost_connection = 1;
    const testing::Server server{&world};
    Follower program{world};
    program.reports = OrderReports{.number = 7, .count = 2};
    static_cast<void>(program.clock.hold());
    program.start(server);

    CHECK(program.messages(4) ==
          std::vector<std::string>{R"(join { program: "arm-1" })", R"(join { program: "arm-1" })",
                                   "confirmation { worked: true reports { order: 7 count: 2 } }",
                                   "confirmation { }"});
}

} // namespace
} // namespace estafet
