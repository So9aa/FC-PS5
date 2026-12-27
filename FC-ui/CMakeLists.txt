cmake_minimum_required(VERSION 3.20)
project(AriseUI CXX)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

# Dear ImGui (the customized copy shipped in ../targetgui) + the Win32/DX11 backends.
set(TG ${CMAKE_CURRENT_SOURCE_DIR}/../targetgui)
add_executable(fcpack fcpack.cpp)

# One exe: the C# worker + data files are packed into payload.bin and embedded as a resource.
set(STAGE ${CMAKE_BINARY_DIR}/stage)
set(ROOT ${CMAKE_CURRENT_SOURCE_DIR}/..)
set(PAYLOAD ${CMAKE_BINARY_DIR}/payload.bin)
add_custom_target(fc_payload
    COMMAND dotnet build "${ROOT}/Arise - RTM.csproj" -c Release -o "${STAGE}" --nologo -v q
    COMMAND ${CMAKE_COMMAND} -E copy_if_different "${ROOT}/outfit_example.txt" "${STAGE}/outfit_example.txt"
    COMMAND ${CMAKE_COMMAND} -E copy_directory "${CMAKE_CURRENT_SOURCE_DIR}/data" "${STAGE}/data"
    # The headless driver ships with the payload, so %LOCALAPPDATA%\FC\arise-cli.ps1 always matches
    # the embedded core.
    COMMAND ${CMAKE_COMMAND} -E copy_if_different "${ROOT}/arise-cli.ps1" "${STAGE}/arise-cli.ps1"
    COMMAND ${CMAKE_COMMAND} -E remove -f "${STAGE}/Arise - RTM.pdb"
    COMMAND fcpack "${STAGE}" "${PAYLOAD}"
    DEPENDS fcpack
    VERBATIM)

configure_file(payload.rc ${CMAKE_BINARY_DIR}/payload.rc COPYONLY)

set(FC_SOURCES
    main.cpp app.cpp core_client.cpp ${CMAKE_BINARY_DIR}/payload.rc
    ${TG}/imgui.cpp ${TG}/imgui_draw.cpp ${TG}/imgui_tables.cpp ${TG}/imgui_widgets.cpp
    ${TG}/backends/imgui_impl_win32.cpp ${TG}/backends/imgui_impl_dx11.cpp)

add_executable(FC WIN32 ${FC_SOURCES})
add_dependencies(FC fc_payload)

target_include_directories(FC PRIVATE ${CMAKE_CURRENT_SOURCE_DIR} ${TG} ${TG}/backends)
target_compile_definitions(FC PRIVATE IMGUI_DEFINE_MATH_OPERATORS UNICODE _UNICODE NOMINMAX _CRT_SECURE_NO_WARNINGS)
if(MSVC)
    target_compile_options(FC PRIVATE /utf-8 /W3 /MP)
endif()
target_link_libraries(FC PRIVATE d3d11 dxgi d3dcompiler dwmapi comdlg32 shell32 windowscodecs ole32)

# FC-release.exe: the same tool with the banner page taken out. The header picture is downloaded from
# the server when GTA connects, so the picture can change without shipping a new exe. Both exes carry
# the same embedded payload (core + vehicles.txt + profile.ini + data), so either one is a single file.
add_executable(FCrelease WIN32 ${FC_SOURCES})
set_target_properties(FCrelease PROPERTIES OUTPUT_NAME "FC-release")
add_dependencies(FCrelease fc_payload)

target_include_directories(FCrelease PRIVATE ${CMAKE_CURRENT_SOURCE_DIR} ${TG} ${TG}/backends)
target_compile_definitions(FCrelease PRIVATE IMGUI_DEFINE_MATH_OPERATORS UNICODE _UNICODE NOMINMAX _CRT_SECURE_NO_WARNINGS ARISE_RELEASE)
if(MSVC)
    target_compile_options(FCrelease PRIVATE /utf-8 /W3 /MP)
endif()
target_link_libraries(FCrelease PRIVATE d3d11 dxgi d3dcompiler dwmapi comdlg32 shell32 windowscodecs ole32)
