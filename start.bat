@echo off
setlocal
cd /d "%~dp0"

set "EXE=host\QScope.Host\bin\Debug\net8.0-windows\QScope.exe"
set "PROJ=host\QScope.Host\QScope.Host.csproj"

if exist "%EXE%" goto :run

echo [QScope] First run - building WPF host...

rem ---- 探测 dotnet：PATH -> Program Files -> Program Files (x86) -> 用户级安装 ----
set "DOTNET="
for /f "delims=" %%i in ('where dotnet 2^>nul') do if not defined DOTNET set "DOTNET=%%i"
if not defined DOTNET if exist "%ProgramFiles%\dotnet\dotnet.exe" set "DOTNET=%ProgramFiles%\dotnet\dotnet.exe"
if not defined DOTNET if exist "%ProgramFiles(x86)%\dotnet\dotnet.exe" set "DOTNET=%ProgramFiles(x86)%\dotnet\dotnet.exe"
if not defined DOTNET if exist "%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe" set "DOTNET=%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe"

if not defined DOTNET (
    echo.
    echo [QScope] .NET SDK not found. Install .NET 8 SDK from:
    echo           https://dotnet.microsoft.com/download/dotnet/8.0
    echo.
    pause
    exit /b 1
)

echo [QScope] Using dotnet: %DOTNET%
"%DOTNET%" build "%PROJ%" -c Debug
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
start "" "%EXE%"
exit /b 0
