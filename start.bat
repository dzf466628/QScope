@echo off
rem IMPORTANT: keep this file pure ASCII with CRLF line endings. Non-ASCII text
rem saved as UTF-8 is misparsed by cmd.exe under the system OEM code page.
setlocal
cd /d "%~dp0"

set "EXE=host\QScope.Host\bin\Debug\net8.0-windows\QScope.exe"
set "PROJ=host\QScope.Host\QScope.Host.csproj"

rem ---- Args: --no-build launches directly; --build (or build) forces a rebuild ----
set "SKIP_BUILD=0"
if /i "%~1"=="--no-build" set "SKIP_BUILD=1"
if /i "%~1"=="--build" set "FORCE_BUILD=1"
if /i "%~1"=="build" set "FORCE_BUILD=1"

if "%SKIP_BUILD%"=="1" goto :run
if not exist "%EXE%" set "FORCE_BUILD=1"

rem ---- Locate dotnet: PATH, then Program Files, Program Files (x86), per-user install ----
set "DOTNET="
for /f "delims=" %%i in ('where dotnet 2^>nul') do if not defined DOTNET set "DOTNET=%%i"
if not defined DOTNET if exist "%ProgramFiles%\dotnet\dotnet.exe" set "DOTNET=%ProgramFiles%\dotnet\dotnet.exe"
if not defined DOTNET if exist "%ProgramFiles(x86)%\dotnet\dotnet.exe" set "DOTNET=%ProgramFiles(x86)%\dotnet\dotnet.exe"
if not defined DOTNET if exist "%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe" set "DOTNET=%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe"

if defined DOTNET goto :build

rem ---- No SDK: run the existing exe if present (may be stale), otherwise guide the user ----
if exist "%EXE%" (
    echo [QScope] .NET SDK not found; launching the existing build directly ^(may be stale^).
    echo [QScope] To build from source, install .NET 8 SDK:
    echo           https://dotnet.microsoft.com/download/dotnet/8.0
    echo.
    goto :run
)
echo [QScope] .NET SDK not found and the app has not been built yet.
echo [QScope] Please install .NET 8 SDK:
echo           https://dotnet.microsoft.com/download/dotnet/8.0
echo.
pause
exit /b 1

:build
echo [QScope] Using dotnet: %DOTNET%
"%DOTNET%" build "%PROJ%" -c Debug --nologo -v minimal
if errorlevel 1 (
    echo.
    echo [QScope] Build failed. Send the errors above to Doubao.
    pause
    exit /b 1
)
if not exist "%EXE%" (
    echo.
    echo [QScope] Build finished but %EXE% was not produced.
    pause
    exit /b 1
)

:run
if not exist "%EXE%" (
    echo [QScope] %EXE% not found.
    pause
    exit /b 1
)
rem A per-user .NET install is not registered globally; the apphost needs DOTNET_ROOT
if not defined DOTNET_ROOT if exist "%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe" set "DOTNET_ROOT=%LOCALAPPDATA%\Microsoft\dotnet"
start "" "%EXE%"
exit /b 0
