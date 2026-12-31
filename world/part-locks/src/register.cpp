#include <gz/plugin/Register.hh>

#include "part_lock_system.hpp"

#include <gz/sim/System.hh>

GZ_ADD_PLUGIN(estafet::locks::PartLockSystem, gz::sim::System,
              estafet::locks::PartLockSystem::ISystemConfigure,
              estafet::locks::PartLockSystem::ISystemPreUpdate)
