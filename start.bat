@echo off
setlocal
cd /d "%~dp0"

set "EXE=host\QScope.Host\bin\Debug\net8.0-windows\QScope.exe"
set "PROJ=host\QScope.Host\QScope.Host.csproj"

rem ---- 参数：--no-build 直接启动（秒开）；--build/build 强制构建 ----
set "SKIP_BUILD=0"
set "FORCE_BUILD=0"
if /i "%~1"=="--no-build" set "SKIP_BUILD=1"
if /i "%~1"=="--build" set "FORCE_BUILD=1"
if /i "%~1"=="build" set "FORCE_BUILD=1"

if "%SKIP_BUILD%"=="1" goto :run
if not exist "%EXE%" set "FORCE_BUILD=1"

rem ---- 探测 dotnet：PATH -> Program Files -> Program Files (x86) -> 用户级安装 ----
set "DOTNET="
for /f "delims=" %%i in ('where dotnet 2^>nul') do if not defined DOTNET set "DOTNET=%%i"
if not defined DOTNET if exist "%ProgramFiles%\dotnet\dotnet.exe" set "DOTNET=%ProgramFiles%\dotnet\dotnet.exe"
if not defined DOTNET if exist "%ProgramFiles(x86)%\dotnet\dotnet.exe" set "DOTNET=%ProgramFiles(x86)%\dotnet\dotnet.exe"
if not defined DOTNET if exist "%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe" set "DOTNET=%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe"

if defined DOTNET goto :build

rem ---- 没装 SDK：已有 exe 就直接启动（可能是旧版本），没有则引导安装 ----
if exist "%EXE%" (
    echo [QScope] 未找到 .NET SDK，跳过构建直接启动已有程序（可能不是最新版本）。
    echo [QScope] 如需从源码构建，请安装 .NET 8 SDK:
    echo           https://dotnet.microsoft.com/download/dotnet/8.0
    echo.
    goto :run
)
echo [QScope] 未找到 .NET SDK，且程序尚未编译。
echo [QScope] 请安装 .NET 8 SDK:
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
start "" "%EXE%"
exit /b 0
