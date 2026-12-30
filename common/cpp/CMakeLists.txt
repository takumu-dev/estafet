# What two or more C++ programs use.
find_package(gRPC REQUIRED)
find_package(Protobuf REQUIRED)
find_package(nlohmann_json REQUIRED)

add_library(
  estafet_common STATIC
  src/log.cpp
  src/options.cpp
  src/program.cpp
  src/run_clock.cpp
  src/text_file.cpp
  src/version.cpp)
add_library(estafet::common ALIAS estafet_common)
target_include_directories(estafet_common PUBLIC include)
target_compile_definitions(estafet_common PRIVATE ESTAFET_VERSION="${PROJECT_VERSION}")
target_link_libraries(estafet_common PRIVATE nlohmann_json::nlohmann_json)
estafet_target_conventions(estafet_common)

# The generated clients of the clock and of the world program.
add_library(estafet_api STATIC)
set(estafet_proto_dir "${CMAKE_CURRENT_BINARY_DIR}/api")
file(MAKE_DIRECTORY "${estafet_proto_dir}/estafet")
foreach(api IN ITEMS clock world)
  set(definition "${PROJECT_SOURCE_DIR}/api/${api}/${api}.proto")
  set(generated "${estafet_proto_dir}/estafet/${api}")
  add_custom_command(
    OUTPUT "${generated}.pb.cc" "${generated}.pb.h" "${generated}.grpc.pb.cc" "${generated}.grpc.pb.h"
    COMMAND
      protobuf::protoc "--proto_path=${PROJECT_SOURCE_DIR}/api/${api}"
      "--cpp_out=${estafet_proto_dir}/estafet" "--grpc_out=${estafet_proto_dir}/estafet"
      "--plugin=protoc-gen-grpc=$<TARGET_FILE:gRPC::grpc_cpp_plugin>" "${definition}"
    DEPENDS "${definition}"
    VERBATIM)
  target_sources(estafet_api PRIVATE "${generated}.pb.cc" "${generated}.grpc.pb.cc")
endforeach()
# The generated code has its own warnings, so it is a system folder and has no strict settings.
target_include_directories(
  estafet_api SYSTEM PUBLIC "${estafet_proto_dir}" PRIVATE "${estafet_proto_dir}/estafet")
target_compile_features(estafet_api PUBLIC cxx_std_23)
target_link_libraries(estafet_api PUBLIC gRPC::grpc++ protobuf::libprotobuf)

# The connections to the clock and to the world program.
add_library(estafet_links STATIC src/clock_link.cpp)
add_library(estafet::links ALIAS estafet_links)
target_link_libraries(estafet_links PUBLIC estafet::common estafet_api)
estafet_target_conventions(estafet_links)

if(BUILD_TESTING)
  # What the tests of two or more programs use.
  add_library(estafet_testing INTERFACE)
  add_library(estafet::testing ALIAS estafet_testing)
  target_include_directories(estafet_testing INTERFACE testing)
  target_link_libraries(estafet_testing INTERFACE estafet::links)

  add_executable(
    estafet_common_tests
    tests/clock_link_tests.cpp
    tests/log_tests.cpp
    tests/options_tests.cpp
    tests/run_clock_tests.cpp
    tests/text_file_tests.cpp
    tests/version_tests.cpp)
  target_link_libraries(
    estafet_common_tests PRIVATE estafet::testing Catch2::Catch2WithMain
                                 nlohmann_json::nlohmann_json)
  target_compile_definitions(
    estafet_common_tests PRIVATE ESTAFET_VERSION_FILE="${PROJECT_SOURCE_DIR}/VERSION")
  estafet_target_conventions(estafet_common_tests)
  # A test that waits for a message that never comes must end.
  catch_discover_tests(estafet_common_tests PROPERTIES TIMEOUT 60)
endif()
