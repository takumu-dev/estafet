cmake_minimum_required(VERSION 3.31)

# The VERSION file has the one version of the product. A change of it runs CMake again.
file(STRINGS VERSION estafet_version LIMIT_COUNT 1)
set_property(DIRECTORY APPEND PROPERTY CMAKE_CONFIGURE_DEPENDS VERSION)

project(estafet VERSION ${estafet_version} LANGUAGES CXX)

# The code has no C++ modules, and clang-tidy cannot read the module options of GCC.
set(CMAKE_CXX_SCAN_FOR_MODULES OFF)

list(APPEND CMAKE_MODULE_PATH "${PROJECT_SOURCE_DIR}/cmake")
include(EstafetConventions)

include(CTest)
if(BUILD_TESTING)
  include(EstafetCatch2)
endif()

add_subdirectory(common/cpp)
# The build of an image has only the folder of its own program.
foreach(program IN ITEMS brontavel-b6 spulvana-w2)
  if(EXISTS "${PROJECT_SOURCE_DIR}/devices/${program}")
    add_subdirectory(devices/${program})
  endif()
endforeach()
