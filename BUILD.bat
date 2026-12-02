@echo off
setlocal
cd /d "%~dp0"
title Espanso Simple Editor - build

rem Builds every package into dist\ with tools\package.ps1. Needs the .NET 10 SDK (a runtime alone cannot build).

set "SDK10="
where dotnet >nul 2>nul
if errorlevel 1 goto :nosdk
for /f "tokens=1" %%V in ('dotnet --list-sdks 2^>nul') do call :checksdk %%V
if not defined SDK10 goto :nosdk

echo Using the .NET SDK %SDK10%
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\package.ps1"
set "RESULT=%ERRORLEVEL%"
echo.
pause
exit /b %RESULT%

:checksdk
echo %~1| findstr /b /c:"10." >nul
if not errorlevel 1 set "SDK10=%~1"
exit /b 0

:nosdk
echo.
echo  The .NET 10 SDK was not found on this computer.
echo  Building needs the SDK. The .NET Desktop Runtime that runs the editor is not enough.
echo.
echo  Download ".NET 10.0 SDK" for Windows x64 from:
echo    https://dotnet.microsoft.com/download/dotnet/10.0
echo  Install it, then run BUILD.bat again.
echo.
pause
exit /b 1
