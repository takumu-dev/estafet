# The program of an arm with a ROS 2 action. The build of api/arm-ros2 must come first: it makes the
# code of the action. scripts/build-arm-interfaces.sh does this.
find_package(nlohmann_json REQUIRED)
find_package(rclcpp REQUIRED)
find_package(rclcpp_action REQUIRED)
find_package(estafet_arm_interfaces REQUIRED)

add_library(
  estafet_arm STATIC
  src/action_server.cpp
  src/kinematics.cpp
  src/mover.cpp
  src/orders.cpp
  src/planned_mover.cpp
  src/run_file.cpp
  src/world_link.cpp)
target_include_directories(estafet_arm PUBLIC src)
target_link_libraries(
  estafet_arm
  PUBLIC estafet::links rclcpp::rclcpp rclcpp_action::rclcpp_action
  PRIVATE estafet_arm_interfaces::estafet_arm_interfaces__rosidl_typesupport_cpp
          nlohmann_json::nlohmann_json)
estafet_target_conventions(estafet_arm)

add_executable(estafet_brontavel_b6 src/main.cpp)
target_link_libraries(estafet_brontavel_b6 PRIVATE estafet_arm)
estafet_target_conventions(estafet_brontavel_b6)
install(TARGETS estafet_brontavel_b6)

if(BUILD_TESTING)
  add_executable(
    estafet_arm_tests
    tests/action_server_tests.cpp
    tests/kinematics_tests.cpp
    tests/mover_tests.cpp
    tests/orders_tests.cpp
    tests/run_file_tests.cpp
    tests/world_link_tests.cpp)
  target_link_libraries(
    estafet_arm_tests
    PRIVATE estafet_arm estafet::testing Catch2::Catch2WithMain nlohmann_json::nlohmann_json
            estafet_arm_interfaces::estafet_arm_interfaces__rosidl_typesupport_cpp
            rclcpp_action::rclcpp_action)
  target_compile_definitions(
    estafet_arm_tests PRIVATE ESTAFET_API_DIR="${PROJECT_SOURCE_DIR}/api")
  estafet_target_conventions(estafet_arm_tests)
  # A test that waits for a message that never comes must end.
  catch_discover_tests(estafet_arm_tests PROPERTIES TIMEOUT 60)
endif()
