# Unveraendertes CMake-Projekt fuer die N3-D-Abnahme: nichts ZehOS-Spezifisches, alles kommt aus der Toolchain-Datei.
cmake_minimum_required(VERSION 3.20)
project(sysroot_check CXX)
set(CMAKE_CXX_STANDARD 23)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
find_package(Threads REQUIRED)
add_executable(sysroot-check-cpp main.cpp)
target_link_libraries(sysroot-check-cpp PRIVATE Threads::Threads)
