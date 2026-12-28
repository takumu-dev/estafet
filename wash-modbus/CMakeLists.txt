# The program of a wash machine with Modbus TCP.
find_package(Threads REQUIRED)
find_package(nlohmann_json REQUIRED)

# Asio has only header files, and no CMake package.
find_path(ESTAFET_ASIO_INCLUDE_DIR asio.hpp REQUIRED)
add_library(estafet_asio INTERFACE)
target_include_directories(estafet_asio SYSTEM INTERFACE "${ESTAFET_ASIO_INCLUDE_DIR}")
target_link_libraries(estafet_asio INTERFACE Threads::Threads)

add_library(
  estafet_wash STATIC
  src/modbus.cpp
  src/modbus_server.cpp
  src/run_file.cpp
  src/wash_registers.cpp
  src/wash_service.cpp
  src/washes.cpp
  src/world_link.cpp)
target_include_directories(estafet_wash PUBLIC src)
target_link_libraries(
  estafet_wash
  PUBLIC estafet::links estafet_asio
  PRIVATE nlohmann_json::nlohmann_json)
estafet_target_conventions(estafet_wash)
# GCC reports a null pointer inside Asio, where it cannot see that a coroutine always has a thread.
set_source_files_properties(
  src/modbus_server.cpp tests/modbus_server_tests.cpp PROPERTIES COMPILE_OPTIONS
                                                                 -Wno-null-dereference)

add_executable(estafet_wash_modbus src/main.cpp)
target_link_libraries(estafet_wash_modbus PRIVATE estafet_wash)
estafet_target_conventions(estafet_wash_modbus)
install(TARGETS estafet_wash_modbus)

if(BUILD_TESTING)
  add_executable(
    estafet_wash_tests
    tests/modbus_server_tests.cpp
    tests/modbus_tests.cpp
    tests/run_file_tests.cpp
    tests/wash_registers_tests.cpp
    tests/wash_service_tests.cpp
    tests/washes_tests.cpp
    tests/world_link_tests.cpp)
  target_link_libraries(
    estafet_wash_tests PRIVATE estafet_wash estafet::testing nlohmann_json::nlohmann_json
                               Catch2::Catch2WithMain)
  target_compile_definitions(
    estafet_wash_tests PRIVATE ESTAFET_API_DIR="${PROJECT_SOURCE_DIR}/api")
  estafet_target_conventions(estafet_wash_tests)
  # A test that waits for a message that never comes must end.
  catch_discover_tests(estafet_wash_tests PROPERTIES TIMEOUT 60)
endif()
