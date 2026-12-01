# CMake-Toolchain fuer native ZehOS-Programme (N3-D): GCC 15.2.0 aus dem Builder-Image gegen das ZehOS-Sysroot.
# Aufruf: cmake -DCMAKE_TOOLCHAIN_FILE=<diese Datei> -DZEHOS_SYSROOT=<sysroot> ... (oder Umgebung ZEHOS_SYSROOT).
set(CMAKE_SYSTEM_NAME Linux)
set(CMAKE_SYSTEM_PROCESSOR x86_64)

if(NOT ZEHOS_SYSROOT)
  set(ZEHOS_SYSROOT "$ENV{ZEHOS_SYSROOT}")
endif()
if(NOT ZEHOS_SYSROOT OR NOT EXISTS "${ZEHOS_SYSROOT}/lib/ld-musl-x86_64.so.1")
  message(FATAL_ERROR "ZEHOS_SYSROOT muss auf ein Sysroot mit lib/ld-musl-x86_64.so.1 zeigen.")
endif()
# Try-Compile-Projekte sehen die Variable sonst nicht.
list(APPEND CMAKE_TRY_COMPILE_PLATFORM_VARIABLES ZEHOS_SYSROOT)

set(CMAKE_SYSROOT "${ZEHOS_SYSROOT}")
set(CMAKE_C_COMPILER gcc)
set(CMAKE_CXX_COMPILER g++)

# Das native Alpine-GCC ist ohne --with-sysroot gebaut: --sysroot verschiebt /usr/include, aber nicht die
# libstdc++-Header und nicht die Bibliothekspfade relativ zum Compiler (/usr/lib). Beides deshalb ausdruecklich
# auf das Sysroot legen, damit kein Header und keine Bibliothek still aus dem Image kommt.
set(_zehos_cxx "${ZEHOS_SYSROOT}/usr/include/c++/15.2.0")
set(CMAKE_CXX_FLAGS_INIT "-nostdinc++ -isystem ${_zehos_cxx} -isystem ${_zehos_cxx}/x86_64-alpine-linux-musl -isystem ${_zehos_cxx}/backward")
# -B: Startdateien (Scrt1.o, crti.o, crtn.o) aus dem Sysroot statt aus /usr/lib des Compilers; -L allein reicht dafuer nicht.
# Die Werte sind *_INIT: Wer CMAKE_EXE_LINKER_FLAGS selbst setzt, ersetzt sie und muss sie uebernehmen
# (zusaetzliche Linkeroptionen deshalb ueber CMAKE_EXE_LINKER_FLAGS_<CONFIG> oder target_link_options).
set(_zehos_link "-B${ZEHOS_SYSROOT}/usr/lib -L${ZEHOS_SYSROOT}/usr/lib -L${ZEHOS_SYSROOT}/lib -Wl,-rpath-link,${ZEHOS_SYSROOT}/usr/lib -Wl,-rpath-link,${ZEHOS_SYSROOT}/lib")
set(CMAKE_EXE_LINKER_FLAGS_INIT "${_zehos_link}")
set(CMAKE_SHARED_LINKER_FLAGS_INIT "${_zehos_link}")
set(CMAKE_MODULE_LINKER_FLAGS_INIT "${_zehos_link}")

set(CMAKE_FIND_ROOT_PATH_MODE_PROGRAM NEVER)
set(CMAKE_FIND_ROOT_PATH_MODE_LIBRARY ONLY)
set(CMAKE_FIND_ROOT_PATH_MODE_INCLUDE ONLY)
set(CMAKE_FIND_ROOT_PATH_MODE_PACKAGE ONLY)
