# The system plugin for the Gazebo server that makes the locks of the parts.
find_package(gz-plugin REQUIRED COMPONENTS register loader)
find_package(gz-sim REQUIRED)
find_package(Protobuf REQUIRED)

# The messages of the two topics.
set(messages_dir "${CMAKE_CURRENT_BINARY_DIR}/api")
file(MAKE_DIRECTORY "${messages_dir}/estafet")
add_library(estafet_part_lock_messages STATIC)
protobuf_generate(
  TARGET estafet_part_lock_messages
  PROTOS "${PROJECT_SOURCE_DIR}/api/part-locks/part_locks.proto"
  IMPORT_DIRS "${PROJECT_SOURCE_DIR}/api/part-locks"
  PROTOC_OUT_DIR "${messages_dir}/estafet")
# The generated code has its own warnings, so it is a system folder and has no strict settings.
target_include_directories(estafet_part_lock_messages SYSTEM PUBLIC "${messages_dir}")
target_compile_features(estafet_part_lock_messages PUBLIC cxx_std_23)
target_link_libraries(estafet_part_lock_messages PUBLIC protobuf::libprotobuf)

add_library(estafet_part_lock_system STATIC src/part_lock_system.cpp src/part_locks.cpp)
target_include_directories(estafet_part_lock_system PUBLIC src)
target_link_libraries(
  estafet_part_lock_system
  PUBLIC estafet_part_lock_messages gz-sim::gz-sim)
estafet_target_conventions(estafet_part_lock_system)
set_target_properties(estafet_part_lock_messages estafet_part_lock_system
                      PROPERTIES POSITION_INDEPENDENT_CODE ON)

# Gazebo loads this library, because the file of the 3D world has its name.
add_library(estafet_part_locks MODULE src/register.cpp)
target_link_libraries(estafet_part_locks PRIVATE estafet_part_lock_system gz-plugin::register)
estafet_target_conventions(estafet_part_locks)
install(TARGETS estafet_part_locks LIBRARY DESTINATION lib)

if(BUILD_TESTING)
  add_executable(estafet_part_locks_tests tests/part_lock_system_tests.cpp
                                          tests/part_locks_tests.cpp)
  target_link_libraries(estafet_part_locks_tests PRIVATE estafet_part_lock_system
                                                         Catch2::Catch2WithMain)
  estafet_target_conventions(estafet_part_locks_tests)

  # A program of its own, because one program cannot have the messages two times.
  add_executable(estafet_part_locks_plugin_tests tests/plugin_tests.cpp)
  target_link_libraries(estafet_part_locks_plugin_tests PRIVATE gz-plugin::loader gz-sim::gz-sim
                                                                Catch2::Catch2WithMain)
  target_compile_definitions(
    estafet_part_locks_plugin_tests
    PRIVATE ESTAFET_PLUGIN_FOLDER="$<TARGET_FILE_DIR:estafet_part_locks>")
  add_dependencies(estafet_part_locks_plugin_tests estafet_part_locks)
  estafet_target_conventions(estafet_part_locks_plugin_tests)

  # A test that waits for a message that never comes must end.
  catch_discover_tests(estafet_part_locks_tests PROPERTIES TIMEOUT 60)
  catch_discover_tests(estafet_part_locks_plugin_tests PROPERTIES TIMEOUT 60)
endif()
