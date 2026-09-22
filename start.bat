@echo off
cd /d "%~dp0"

set "DOTNET=C:\Program Files\dotnet\dotnet.exe"
set "EXE=host\QSCOPE.Host\bin\Debug\net8.0-windows\QSCOPE.exe"

if not exist "%EXE%" (
    echo [QSCOPE] First run - building WPF host...
    "%DOTNET%" build "host\QSCOPE.Host\QSCOPE.Host.csproj" -c Debug
    if errorlevel 1 (
        echo.
        echo [QSCOPE] Build failed. Send the errors above to Doubao.
        pause
        exit /b 1
    )
)

start "" "%EXE%"
exit /b 0
