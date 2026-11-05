cmake_minimum_required(VERSION 3.21)
project(virtualvision_cpp_samples CXX)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

# Plain Modbus TCP sample: no third-party dependencies.
if(WIN32)
  add_executable(modbus_client modbus_client.cpp)
  target_link_libraries(modbus_client PRIVATE ws2_32)
endif()

# gRPC sample: needs gRPC and Protobuf, for example from vcpkg with -DCMAKE_TOOLCHAIN_FILE=<vcpkg>/scripts/buildsystems/vcpkg.cmake
find_package(gRPC CONFIG QUIET)
find_package(Protobuf CONFIG QUIET)
if(gRPC_FOUND AND Protobuf_FOUND)
  set(PROTO_ROOT "${CMAKE_CURRENT_SOURCE_DIR}/../proto")
  set(PROTO_FILE "${PROTO_ROOT}/virtualvision/v1/virtualvision.proto")
  set(GENERATED "${CMAKE_CURRENT_BINARY_DIR}/generated")
  file(MAKE_DIRECTORY "${GENERATED}")
  get_target_property(GRPC_CPP_PLUGIN gRPC::grpc_cpp_plugin LOCATION)
  set(GENERATED_SOURCES
      "${GENERATED}/virtualvision/v1/virtualvision.pb.cc"
      "${GENERATED}/virtualvision/v1/virtualvision.grpc.pb.cc")
  add_custom_command(
    OUTPUT ${GENERATED_SOURCES}
    COMMAND protobuf::protoc
            -I "${PROTO_ROOT}"
            --cpp_out "${GENERATED}"
            --grpc_out "${GENERATED}"
            --plugin=protoc-gen-grpc=${GRPC_CPP_PLUGIN}
            "${PROTO_FILE}"
    DEPENDS "${PROTO_FILE}")
  add_executable(pick_and_place pick_and_place.cpp ${GENERATED_SOURCES})
  target_include_directories(pick_and_place PRIVATE "${GENERATED}")
  target_link_libraries(pick_and_place PRIVATE gRPC::grpc++ protobuf::libprotobuf)
else()
  message(STATUS "gRPC not found: skipping the pick_and_place sample.")
endif()
