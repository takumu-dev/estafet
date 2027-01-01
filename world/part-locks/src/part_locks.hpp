#pragma once

#include <gz/sim/Entity.hh>
#include <gz/sim/EntityComponentManager.hh>

#include <compare>
#include <expected>
#include <map>
#include <string>
#include <vector>

namespace estafet::locks {

/// A lock between a part and the object that holds it.
struct Lock {
    std::string holder;
    std::string part;

    auto operator<=>(const Lock&) const = default;
};

/// Why a lock did not close, in one sentence.
struct Refusal {
    std::string reason;
};

/// Makes the locks in a Gazebo world, and knows which ones are closed. A part has a maximum of one
/// lock.
class PartLocks {
  public:
    /// Keeps the part where it is now, seen from this link of the holder. A closed lock stays
    /// closed.
    [[nodiscard]] std::expected<void, Refusal>
    close(gz::sim::EntityComponentManager& world, const Lock& lock, const std::string& holder_link);

    /// Releases the part, when this holder has it.
    void open(gz::sim::EntityComponentManager& world, const Lock& lock);

    /// All closed locks, in the sequence of the names of the parts.
    [[nodiscard]] std::vector<Lock> closed() const;

  private:
    struct Closed {
        std::string holder;
        gz::sim::Entity joint;
    };

    /// The closed locks, by the name of the part.
    std::map<std::string, Closed> closed_;
};

} // namespace estafet::locks
