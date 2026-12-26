add_library(estafet_common STATIC src/version.cpp)
add_library(estafet::common ALIAS estafet_common)
target_include_directories(estafet_common PUBLIC include)
target_compile_definitions(estafet_common PRIVATE ESTAFET_VERSION="${PROJECT_VERSION}")
estafet_target_conventions(estafet_common)

if(BUILD_TESTING)
  add_executable(estafet_common_tests tests/version_tests.cpp)
  target_link_libraries(estafet_common_tests PRIVATE estafet::common Catch2::Catch2WithMain)
  target_compile_definitions(
    estafet_common_tests PRIVATE ESTAFET_VERSION_FILE="${PROJECT_SOURCE_DIR}/VERSION")
  estafet_target_conventions(estafet_common_tests)
  catch_discover_tests(estafet_common_tests)
endif()
