@echo off
cd /d "%~dp0"

set "DOTNET=C:\Program Files\dotnet\dotnet.exe"
set "EXE=host\QScope.Host\bin\Debug\net8.0-windows\QScope.exe"

if not exist "%EXE%" (
    echo [QScope] First run - building WPF host...
    "%DOTNET%" build "host\QScope.Host\QScope.Host.csproj" -c Debug
    if errorlevel 1 (
        echo.
        echo [QScope] Build failed. Send the errors above to Doubao.
        pause
        exit /b 1
    )
)

start "" "%EXE%"
exit /b 0
