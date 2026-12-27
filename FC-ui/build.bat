@echo off
rem Builds FC.exe and FC-release.exe: one exe each, with the C# worker, data and unlocker embedded.
rem Needs VS 2022 (C++), CMake and the .NET SDK.
call "C:\Program Files\Microsoft Visual Studio\2022\Community\Common7\Tools\VsDevCmd.bat" -arch=x64 >nul
cmake -S "%~dp0." -B "%~dp0build" -G "Visual Studio 17 2022" -A x64 || exit /b 1
cmake --build "%~dp0build" --config Release || exit /b 1
echo Built: %~dp0build\Release\FC.exe
echo Built: %~dp0build\Release\FC-release.exe
