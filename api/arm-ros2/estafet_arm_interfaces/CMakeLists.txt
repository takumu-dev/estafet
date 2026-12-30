# The build of ROS 2 makes the C and C++ code for the action, also for other ROS 2 programs.
cmake_minimum_required(VERSION 3.31)
project(estafet_arm_interfaces LANGUAGES C CXX)

find_package(ament_cmake REQUIRED)
find_package(rosidl_default_generators REQUIRED)

rosidl_generate_interfaces(${PROJECT_NAME} action/MovePart.action)

ament_export_dependencies(rosidl_default_runtime)
ament_package()
