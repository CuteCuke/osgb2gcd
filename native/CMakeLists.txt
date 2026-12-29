cmake_minimum_required(VERSION 3.25)
project(osgb2cass_engine LANGUAGES CXX)
set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
find_package(OpenSceneGraph 3.6 REQUIRED COMPONENTS osg osgDB osgUtil)
find_package(GDAL CONFIG REQUIRED)
add_executable(osgb2cass_engine main.cpp)
set(OSG_VCPKG_ROOT "${CMAKE_CURRENT_BINARY_DIR}/vcpkg_installed/${VCPKG_TARGET_TRIPLET}")
set(OSG_VCPKG_INCLUDE_DIR "${OSG_VCPKG_ROOT}/include")
if(NOT EXISTS "${OSG_VCPKG_INCLUDE_DIR}/osg/Array" AND DEFINED _VCPKG_INSTALLED_DIR)
    set(OSG_VCPKG_INCLUDE_DIR "${_VCPKG_INSTALLED_DIR}/${VCPKG_TARGET_TRIPLET}/include")
endif()
target_include_directories(osgb2cass_engine PRIVATE
    ${OSG_VCPKG_INCLUDE_DIR}
    ${OPENSCENEGRAPH_INCLUDE_DIRS}
)
target_link_libraries(osgb2cass_engine PRIVATE ${OPENSCENEGRAPH_LIBRARIES} GDAL::GDAL)
if(EXISTS "${OSG_VCPKG_ROOT}/plugins")
  add_custom_command(TARGET osgb2cass_engine POST_BUILD
    COMMAND ${CMAKE_COMMAND} -E copy_directory
      "${OSG_VCPKG_ROOT}/plugins" "$<TARGET_FILE_DIR:osgb2cass_engine>/plugins"
    COMMAND ${CMAKE_COMMAND} -E copy_directory
      "${OSG_VCPKG_ROOT}/bin" "$<TARGET_FILE_DIR:osgb2cass_engine>"
  )
endif()
foreach(data_dir IN ITEMS gdal proj)
  if(EXISTS "${OSG_VCPKG_ROOT}/share/${data_dir}")
    add_custom_command(TARGET osgb2cass_engine POST_BUILD
      COMMAND ${CMAKE_COMMAND} -E copy_directory
        "${OSG_VCPKG_ROOT}/share/${data_dir}" "$<TARGET_FILE_DIR:osgb2cass_engine>/${data_dir}-data"
    )
  endif()
endforeach()
set(MSVC_RUNTIME_DIR "${CMAKE_CURRENT_SOURCE_DIR}/msvc-runtime")
if(MSVC AND EXISTS "${MSVC_RUNTIME_DIR}")
  file(GLOB MSVC_RUNTIME_DLLS "${MSVC_RUNTIME_DIR}/*.dll")
  if(MSVC_RUNTIME_DLLS)
    add_custom_command(TARGET osgb2cass_engine POST_BUILD
      COMMAND ${CMAKE_COMMAND} -E copy_if_different
        ${MSVC_RUNTIME_DLLS} "$<TARGET_FILE_DIR:osgb2cass_engine>"
      COMMENT "Copying app-local MSVC runtime DLLs"
    )
  endif()
endif()
if(MSVC)
  target_compile_options(osgb2cass_engine PRIVATE /W4 /permissive- /utf-8)
  target_compile_definitions(osgb2cass_engine PRIVATE NOMINMAX WIN32_LEAN_AND_MEAN)
endif()
