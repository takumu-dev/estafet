# The program of an arm with a ROS 2 action. The build of api/arm-ros2 must come first: it makes the
# code of the action. scripts/build-arm-interfaces.sh does this.
find_package(gRPC REQUIRED)
find_package(Protobuf REQUIRED)
find_package(nlohmann_json REQUIRED)
find_package(rclcpp REQUIRED)
find_package(rclcpp_action REQUIRED)
find_package(estafet_arm_interfaces REQUIRED)

# The clients of the clock and of the world program.
add_library(estafet_arm_api STATIC)
set(estafet_arm_proto_dir "${CMAKE_CURRENT_BINARY_DIR}/api")
file(MAKE_DIRECTORY "${estafet_arm_proto_dir}/estafet")
foreach(api IN ITEMS clock world)
  set(definition "${PROJECT_SOURCE_DIR}/api/${api}/${api}.proto")
  set(generated "${estafet_arm_proto_dir}/estafet/${api}")
  add_custom_command(
    OUTPUT "${generated}.pb.cc" "${generated}.pb.h" "${generated}.grpc.pb.cc" "${generated}.grpc.pb.h"
    COMMAND
      protobuf::protoc "--proto_path=${PROJECT_SOURCE_DIR}/api/${api}"
      "--cpp_out=${estafet_arm_proto_dir}/estafet" "--grpc_out=${estafet_arm_proto_dir}/estafet"
      "--plugin=protoc-gen-grpc=$<TARGET_FILE:gRPC::grpc_cpp_plugin>" "${definition}"
    DEPENDS "${definition}"
    VERBATIM)
  target_sources(estafet_arm_api PRIVATE "${generated}.pb.cc" "${generated}.grpc.pb.cc")
endforeach()
# The generated code has its own warnings, so it is a system folder and has no strict settings.
target_include_directories(
  estafet_arm_api SYSTEM PUBLIC "${estafet_arm_proto_dir}" PRIVATE "${estafet_arm_proto_dir}/estafet")
target_compile_features(estafet_arm_api PUBLIC cxx_std_23)
target_link_libraries(estafet_arm_api PUBLIC gRPC::grpc++ protobuf::libprotobuf)

add_library(
  estafet_arm STATIC
  src/action_server.cpp
  src/clock_link.cpp
  src/kinematics.cpp
  src/log.cpp
  src/mover.cpp
  src/options.cpp
  src/orders.cpp
  src/planned_mover.cpp
  src/run_clock.cpp
  src/run_file.cpp
  src/world_link.cpp)
target_include_directories(estafet_arm PUBLIC src)
target_link_libraries(
  estafet_arm
  PUBLIC estafet_arm_api rclcpp::rclcpp rclcpp_action::rclcpp_action
  PRIVATE estafet_arm_interfaces::estafet_arm_interfaces__rosidl_typesupport_cpp
          nlohmann_json::nlohmann_json)
estafet_target_conventions(estafet_arm)

add_executable(estafet_arm_ros2 src/main.cpp)
target_link_libraries(estafet_arm_ros2 PRIVATE estafet_arm)
estafet_target_conventions(estafet_arm_ros2)
install(TARGETS estafet_arm_ros2)

if(BUILD_TESTING)
  add_executable(
    estafet_arm_tests
    tests/action_server_tests.cpp
    tests/clock_link_tests.cpp
    tests/kinematics_tests.cpp
    tests/log_tests.cpp
    tests/mover_tests.cpp
    tests/options_tests.cpp
    tests/orders_tests.cpp
    tests/run_clock_tests.cpp
    tests/run_file_tests.cpp
    tests/world_link_tests.cpp)
  target_link_libraries(
    estafet_arm_tests
    PRIVATE estafet_arm Catch2::Catch2WithMain nlohmann_json::nlohmann_json
            estafet_arm_interfaces::estafet_arm_interfaces__rosidl_typesupport_cpp
            rclcpp_action::rclcpp_action)
  target_compile_definitions(
    estafet_arm_tests PRIVATE ESTAFET_API_DIR="${PROJECT_SOURCE_DIR}/api")
  estafet_target_conventions(estafet_arm_tests)
  # A test that waits for a message that never comes must end.
  catch_discover_tests(estafet_arm_tests PROPERTIES TIMEOUT 60)
endif()
