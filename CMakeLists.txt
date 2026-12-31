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

# The build of an image has only the folders that its own program needs.
foreach(folder IN ITEMS common/cpp devices/brontavel-b6 devices/spulvana-w2 world/part-locks)
  if(EXISTS "${PROJECT_SOURCE_DIR}/${folder}")
    add_subdirectory(${folder})
  endif()
endforeach()
