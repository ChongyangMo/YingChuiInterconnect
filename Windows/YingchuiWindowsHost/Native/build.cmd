@echo off
setlocal
cd /d "%~dp0"
call "C:\Program Files\Microsoft Visual Studio\18\Professional\VC\Auxiliary\Build\vcvars64.bat" >nul
if errorlevel 1 exit /b 1
if not exist build mkdir build
cl /nologo /std:c++20 /O2 /EHsc /W4 /utf-8 /MT /LD /DUNICODE /D_UNICODE /Fo:build\ bridge.cpp WindowsStream\host\capture*.cpp WindowsStream\host\encoder*.cpp WindowsStream\host\gpu_convert.cpp WindowsStream\host\stream.cpp /Fe:build\YingchuiCapture.dll /link d3d11.lib dxgi.lib mfplat.lib mfuuid.lib wmcodecdspuuid.lib strmiids.lib winmm.lib user32.lib gdi32.lib ole32.lib oleaut32.lib
exit /b %errorlevel%
