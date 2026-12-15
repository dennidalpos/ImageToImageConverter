# libheif as one self-contained heif.dll: static CRT and static codecs (kvazaar) inside it.
set(VCPKG_TARGET_ARCHITECTURE x64)
set(VCPKG_CRT_LINKAGE static)
set(VCPKG_LIBRARY_LINKAGE static)
set(VCPKG_BUILD_TYPE release)
if(PORT STREQUAL "libheif")
    set(VCPKG_LIBRARY_LINKAGE dynamic)
endif()
