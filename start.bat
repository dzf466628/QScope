@echo off
rem IMPORTANT: keep this file pure ASCII with CRLF line endings. Non-ASCII text
rem saved as UTF-8 is misparsed by cmd.exe under the system OEM code page.
setlocal
cd /d "%~dp0"
chcp 65001 >nul

set "EXE=host\QScope.Host\bin\Debug\net8.0-windows\QScope.exe"
set "PROJ=host\QScope.Host\QScope.Host.csproj"
set "SMOKE_EXE=tests\smoke\HostSmoke\bin\Debug\net8.0-windows\HostSmoke.exe"
set "SMOKE_PROJ=tests\smoke\HostSmoke\HostSmoke.csproj"
set "WEB_SMOKE_EXE=tests\smoke\WebSmoke\bin\Debug\net8.0-windows\WebSmoke.exe"
set "WEB_SMOKE_PROJ=tests\smoke\WebSmoke\WebSmoke.csproj"
set "WEB_ACC_EXE=tests\acceptance\WebAcceptance\bin\Debug\net8.0-windows\WebAcceptance.exe"
set "WEB_ACC_PROJ=tests\acceptance\WebAcceptance\WebAcceptance.csproj"
set "VP_SMOKE_EXE=tests\smoke\ViewportSmoke\bin\Debug\net8.0-windows\ViewportSmoke.exe"
set "VP_SMOKE_PROJ=tests\smoke\ViewportSmoke\ViewportSmoke.csproj"
set "UI_SMOKE_EXE=tests\smoke\UiSmoke\bin\Debug\net8.0-windows\UiSmoke.exe"
set "UI_SMOKE_PROJ=tests\smoke\UiSmoke\UiSmoke.csproj"
set "WPF_SMOKE_EXE=tests\smoke\WpfSmoke\bin\Debug\net8.0-windows\WpfSmoke.exe"
set "WPF_SMOKE_PROJ=tests\smoke\WpfSmoke\WpfSmoke.csproj"
set "WPF_HOST_SMOKE_EXE=tests\smoke\WpfHostSmoke\bin\Debug\net8.0-windows\WpfHostSmoke.exe"
set "WPF_HOST_SMOKE_PROJ=tests\smoke\WpfHostSmoke\WpfHostSmoke.csproj"
set "UIA_SMOKE_EXE=tests\smoke\UiaSmoke\bin\Debug\net8.0-windows\UiaSmoke.exe"
set "UIA_SMOKE_PROJ=tests\smoke\UiaSmoke\UiaSmoke.csproj"
set "ROOT=%~dp0"

rem ---- Quick commands ----
rem start.bat                    launch the existing build (no rebuild)
rem start.bat build              rebuild, then launch
rem start.bat test               run all Python regression scripts
rem start.bat e2e                run the injection end-to-end test
rem start.bat wtest              run the multi-dialog probe regression (smoke_windows.py)
rem start.bat smoke [dir]        build and run the C# host smoke test
rem start.bat web-smoke          build and run the web mode smoke test
rem start.bat accept-pyqt DIR    full-chain acceptance on a real PyQt project
rem start.bat accept-web DIR     full-chain acceptance on a real web project
rem start.bat wpf-smoke          build and run both WPF smokes (probe + host path)
rem start.bat publish [DIR]      build a distributable folder (host + agent probe)
rem start.bat build-all          build the WHOLE solution (host + every test project)
rem start.bat open-tests         open the tests folder in Explorer
rem start.bat help               show this help
if /i "%~1"=="test" goto :test_all
if /i "%~1"=="tests" goto :test_all
if /i "%~1"=="--test" goto :test_all
if /i "%~1"=="e2e" goto :test_e2e
if /i "%~1"=="--e2e" goto :test_e2e
if /i "%~1"=="wtest" goto :test_windows
if /i "%~1"=="--wtest" goto :test_windows
if /i "%~1"=="smoke" goto :test_smoke
if /i "%~1"=="--smoke" goto :test_smoke
if /i "%~1"=="web-smoke" goto :test_websmoke
if /i "%~1"=="--web-smoke" goto :test_websmoke
if /i "%~1"=="vp-smoke" goto :test_viewportsmoke
if /i "%~1"=="--vp-smoke" goto :test_viewportsmoke
if /i "%~1"=="ui-smoke" goto :test_uismoke
if /i "%~1"=="--ui-smoke" goto :test_uismoke
if /i "%~1"=="wpf-smoke" goto :test_wpfsmoke
if /i "%~1"=="--wpf-smoke" goto :test_wpfsmoke
if /i "%~1"=="uia-smoke" goto :test_uiasmoke
if /i "%~1"=="--uia-smoke" goto :test_uiasmoke
if /i "%~1"=="accept-pyqt" goto :accept_pyqt
if /i "%~1"=="--accept-pyqt" goto :accept_pyqt
if /i "%~1"=="accept-web" goto :accept_web
if /i "%~1"=="--accept-web" goto :accept_web
if /i "%~1"=="publish" goto :publish
if /i "%~1"=="--publish" goto :publish
if /i "%~1"=="build-all" goto :build_all
if /i "%~1"=="--build-all" goto :build_all
if /i "%~1"=="open-tests" goto :open_tests
if /i "%~1"=="--open-tests" goto :open_tests
if /i "%~1"=="help" goto :help
if /i "%~1"=="--help" goto :help

rem ---- Args: default launches the existing build; build / --build rebuilds first ----
rem Default does NOT build: rebuilding on every launch is slow, and ArchPacks.targets
rem would copy uninstalled pack folders back into plugins/.
set "SKIP_BUILD=1"
if /i "%~1"=="--build" set "SKIP_BUILD=0"
if /i "%~1"=="build" set "SKIP_BUILD=0"
if /i "%~1"=="--no-build" set "SKIP_BUILD=1"
if not exist "%EXE%" set "SKIP_BUILD=0"

if "%SKIP_BUILD%"=="1" goto :run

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
    echo [QScope] Build failed. See the errors above. If it keeps failing, copy this
    echo          folder's path and the errors when reporting the problem.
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

:find_python
set "PYTHON_EXE="
if defined QScopePython if exist "%QScopePython%" set "PYTHON_EXE=%QScopePython%"
if not defined PYTHON_EXE if exist "%ROOT%.venv\Scripts\python.exe" set "PYTHON_EXE=%ROOT%.venv\Scripts\python.exe"
if not defined PYTHON_EXE if exist "%ROOT%venv\Scripts\python.exe" set "PYTHON_EXE=%ROOT%venv\Scripts\python.exe"
if not defined PYTHON_EXE if exist "%ROOT%env\Scripts\python.exe" set "PYTHON_EXE=%ROOT%env\Scripts\python.exe"
if not defined PYTHON_EXE for /f "delims=" %%i in ('where python 2^>nul ^| findstr /v /i "WindowsApps"') do if not defined PYTHON_EXE set "PYTHON_EXE=%%i"
if not defined PYTHON_EXE for /f "delims=" %%i in ('where py 2^>nul') do if not defined PYTHON_EXE set "PYTHON_EXE=%%i"
exit /b 0

:prepare_python
call :find_python
if defined PYTHON_EXE exit /b 0
echo [QScope] Python was not found.
echo [QScope] Install Python 3 or set QScopePython to python.exe.
pause
exit /b 1

:test_env
call :prepare_python
if errorlevel 1 exit /b 1
set "PYTHONPATH=%ROOT%agent;%PYTHONPATH%"
set "QT_QPA_PLATFORM=offscreen"
exit /b 0

:test_all
call :test_env
if errorlevel 1 exit /b 1
echo [QScope] Running Python regression tests...
"%PYTHON_EXE%" "%ROOT%tests\unit\run_all.py"
set "RC=%ERRORLEVEL%"
echo.
if "%RC%"=="0" (
    echo [QScope] Python regression tests passed.
) else (
    echo [QScope] Python regression tests finished with failures. Code=%RC%
)
pause
exit /b %RC%

:test_e2e
call :test_env
if errorlevel 1 exit /b 1
echo [QScope] Running injection end-to-end test...
"%PYTHON_EXE%" "%ROOT%tests\acceptance\e2e_injection.py"
set "RC=%ERRORLEVEL%"
echo.
if "%RC%"=="0" (
    echo [QScope] E2E test passed.
) else (
    echo [QScope] E2E test failed. Code=%RC%
)
pause
exit /b %RC%

:test_windows
call :test_env
if errorlevel 1 exit /b 1
echo [QScope] Running multi-dialog probe regression (smoke_windows.py)...
"%PYTHON_EXE%" "%ROOT%tests\smoke\smoke_windows.py"
set "RC=%ERRORLEVEL%"
echo.
if "%RC%"=="0" (
    echo [QScope] Window smoke passed.
) else (
    echo [QScope] Window smoke failed. Code=%RC%
)
pause
exit /b %RC%

:test_smoke
call :find_dotnet
if not defined DOTNET (
    echo [QScope] .NET SDK was not found.
    echo [QScope] Install .NET 8 SDK or set DOTNET_ROOT.
    pause
    exit /b 1
)
echo [QScope] Building HostSmoke...
"%DOTNET%" build "%SMOKE_PROJ%" -c Debug --nologo -v minimal
if errorlevel 1 (
    echo [QScope] HostSmoke build failed.
    pause
    exit /b 1
)
if not exist "%SMOKE_EXE%" (
    echo [QScope] HostSmoke executable was not produced.
    pause
    exit /b 1
)
echo [QScope] Running HostSmoke...
rem With no argument, use the bundled PyQt fixture project (tests\fixtures\pyqt_demo)
rem so this full-chain smoke runs on any machine; pass a directory to test your own.
rem The fixture ships without a venv, so the interpreter is QScopePython / the detected one (needs PyQt6).
call :find_python
if defined PYTHON_EXE set "QSCOPE_TEST_PYTHON=%PYTHON_EXE%"
if "%~2"=="" (
    "%SMOKE_EXE%" "%ROOT%tests\fixtures\pyqt_demo"
) else (
    "%SMOKE_EXE%" "%~2"
)
set "RC=%ERRORLEVEL%"
echo.
if "%RC%"=="0" (
    echo [QScope] HostSmoke passed.
) else (
    echo [QScope] HostSmoke finished with failures. Code=%RC%
)
pause
exit /b %RC%

:test_websmoke
call :find_dotnet
if not defined DOTNET (
    echo [QScope] .NET SDK was not found.
    echo [QScope] Install .NET 8 SDK or set DOTNET_ROOT.
    pause
    exit /b 1
)
echo [QScope] Building WebSmoke...
"%DOTNET%" build "%WEB_SMOKE_PROJ%" -c Debug -p:UseSharedCompilation=false --nologo -v minimal
if errorlevel 1 (
    echo [QScope] WebSmoke build failed.
    pause
    exit /b 1
)
if not exist "%WEB_SMOKE_EXE%" (
    echo [QScope] WebSmoke executable was not produced.
    pause
    exit /b 1
)
echo [QScope] Running WebSmoke...
if "%~2"=="" (
    "%WEB_SMOKE_EXE%"
) else (
    "%WEB_SMOKE_EXE%" "%~2"
)
set "RC=%ERRORLEVEL%"
echo.
if "%RC%"=="0" (
    echo [QScope] WebSmoke passed.
) else (
    echo [QScope] WebSmoke finished with failures. Code=%RC%
)
pause
exit /b %RC%

rem UIA smoke: one entry -- the process-out-of-proc UIA channel (WinUI 3 demo).
rem It publishes demos/winui-app first, then drives it over UI Automation.
:test_uiasmoke
call :find_dotnet
if not defined DOTNET (
    echo [QScope] .NET SDK was not found.
    echo [QScope] Install .NET 8 SDK or set DOTNET_ROOT.
    pause
    exit /b 1
)
echo [QScope] Building UiaSmoke...
"%DOTNET%" build "%UIA_SMOKE_PROJ%" -c Debug --nologo -v minimal
if errorlevel 1 (
    echo [QScope] UiaSmoke build failed.
    pause
    exit /b 1
)
echo [QScope] Running UiaSmoke (publishes the WinUI 3 demo first)...
"%UIA_SMOKE_EXE%"
set "RC=%ERRORLEVEL%"
echo.
if "%RC%"=="0" (
    echo [QScope] UiaSmoke passed.
) else (
    echo [QScope] UiaSmoke finished with failures. Code=%RC%
)
pause
exit /b %RC%

rem WPF smokes: two entries -- package probe (WpfSmoke) and the real host path
rem (WpfHostSmoke). Run them one after another: both drive the same fixture app
rem and both need a desktop session, so parallel runs time out.
:test_wpfsmoke
call :find_dotnet
if not defined DOTNET (
    echo [QScope] .NET SDK was not found.
    echo [QScope] Install .NET 8 SDK or set DOTNET_ROOT.
    pause
    exit /b 1
)
echo [QScope] Building WPF smokes...
"%DOTNET%" build "%WPF_SMOKE_PROJ%" -c Debug -p:UseSharedCompilation=false --nologo -v minimal
if errorlevel 1 (
    echo [QScope] WpfSmoke build failed.
    pause
    exit /b 1
)
"%DOTNET%" build "%WPF_HOST_SMOKE_PROJ%" -c Debug -p:UseSharedCompilation=false --nologo -v minimal
if errorlevel 1 (
    echo [QScope] WpfHostSmoke build failed.
    pause
    exit /b 1
)
echo [QScope] Running WpfSmoke...
"%WPF_SMOKE_EXE%"
set "RC=%ERRORLEVEL%"
if not "%RC%"=="0" goto :wpf_smoke_summary
echo [QScope] Running WpfHostSmoke...
"%WPF_HOST_SMOKE_EXE%"
set "RC=%ERRORLEVEL%"
:wpf_smoke_summary
echo.
if "%RC%"=="0" (
    echo [QScope] WPF smokes passed.
) else (
    echo [QScope] WPF smokes finished with failures. Code=%RC%
)
pause
exit /b %RC%

rem Viewport scaling smoke: real WebView2 + CDP device emulation, then measure
rem the geometry to answer "does the right edge get cut off".
:test_viewportsmoke
call :find_dotnet
if not defined DOTNET (
    echo [QScope] .NET SDK was not found.
    echo [QScope] Install .NET 8 SDK or set DOTNET_ROOT.
    pause
    exit /b 1
)
echo [QScope] Building viewportsmoke...
"%DOTNET%" build "%VP_SMOKE_PROJ%" -c Debug -p:UseSharedCompilation=false --nologo -v minimal
if errorlevel 1 (
    echo [QScope] viewportsmoke build failed.
    pause
    exit /b 1
)
if not exist "%VP_SMOKE_EXE%" (
    echo [QScope] viewportsmoke executable was not produced.
    pause
    exit /b 1
)
echo [QScope] Running viewportsmoke...
"%VP_SMOKE_EXE%"
set "RC=%ERRORLEVEL%"
echo.
if "%RC%"=="0" (
    echo [QScope] viewportsmoke passed.
) else (
    echo [QScope] viewportsmoke finished with failures. Code=%RC%
)
pause
exit /b %RC%

rem Off-screen UI smoke: renders every panel/dialog to PNG without showing
rem any window (no desktop interference), then asserts 67 key facts.
:test_uismoke
call :find_dotnet
if not defined DOTNET (
    echo [QScope] .NET SDK was not found.
    echo [QScope] Install .NET 8 SDK or set DOTNET_ROOT.
    pause
    exit /b 1
)
echo [QScope] Building uismoke...
"%DOTNET%" build "%UI_SMOKE_PROJ%" -c Debug -p:UseSharedCompilation=false --nologo -v minimal
if errorlevel 1 (
    echo [QScope] uismoke build failed.
    pause
    exit /b 1
)
if not exist "%UI_SMOKE_EXE%" (
    echo [QScope] uismoke executable was not produced.
    pause
    exit /b 1
)
echo [QScope] Running uismoke...
"%UI_SMOKE_EXE%"
set "RC=%ERRORLEVEL%"
echo.
if "%RC%"=="0" (
    echo [QScope] uismoke passed.
) else (
    echo [QScope] uismoke finished with failures. Code=%RC%
)
pause
exit /b %RC%

:accept_pyqt
rem Full-chain acceptance on a real PyQt project (injection -> tree -> SET ->
rem patch -> apply). Stage two runs on a COPY, the real project is never modified.
call :test_env
if errorlevel 1 exit /b 1
if "%~2"=="" (
    echo [QScope] Usage: start.bat accept-pyqt ^<PyQt project root^>
    pause
    exit /b 1
)
echo [QScope] Running PyQt full-chain acceptance...
"%PYTHON_EXE%" "%ROOT%tests\acceptance\acceptance_pyqt_project.py" "%~2"
set "RC=%ERRORLEVEL%"
echo.
if "%RC%"=="0" (
    echo [QScope] PyQt acceptance passed.
) else (
    echo [QScope] PyQt acceptance finished with failures. Code=%RC%
)
pause
exit /b %RC%

:accept_web
rem Full-chain acceptance on a real web project (load -> enum -> edit ->
rem patch -> write back). Write-back runs on a COPY of the project.
call :find_dotnet
if not defined DOTNET (
    echo [QScope] .NET SDK was not found.
    pause
    exit /b 1
)
if "%~2"=="" (
    echo [QScope] Usage: start.bat accept-web ^<web project root^>
    pause
    exit /b 1
)
echo [QScope] Building WebAcceptance...
"%DOTNET%" build "%WEB_ACC_PROJ%" -c Debug -p:UseSharedCompilation=false --nologo -v minimal
if errorlevel 1 (
    echo [QScope] WebAcceptance build failed.
    pause
    exit /b 1
)
echo [QScope] Running WebAcceptance...
"%WEB_ACC_EXE%" "%~2"
set "RC=%ERRORLEVEL%"
echo.
if "%RC%"=="0" (
    echo [QScope] Web acceptance passed.
) else (
    echo [QScope] Web acceptance finished with failures. Code=%RC%
)
pause
exit /b %RC%

:publish
rem Build a distributable folder: published host + the agent probe next to it.
rem LocateAgentDir walks up at most 7 levels from the exe looking for
rem agent\sitecustomize.py, so a bare `dotnet publish` output CANNOT find the
rem probe and PyQt mode would be dead on a copied build.
call :find_dotnet
if not defined DOTNET (
    echo [QScope] .NET SDK was not found. Install .NET 8 SDK first.
    pause
    exit /b 1
)
set "OUTDIR=%~2"
if "%OUTDIR%"=="" set "OUTDIR=%ROOT%dist\QScope"
echo [QScope] Publishing host to "%OUTDIR%" ...
rem Self-contained on purpose: the shipped 1.3.12 setup is 50MB and needs no
rem .NET runtime on the target machine. A plain publish yields an 8MB
rem framework-dependent build that silently requires .NET 8 Desktop Runtime
rem -- different from what users already have. Keep the flag explicit.
"%DOTNET%" publish "%PROJ%" -c Release -r win-x64 --self-contained true -o "%OUTDIR%" --nologo -v minimal
if errorlevel 1 (
    echo [QScope] Publish failed.
    pause
    exit /b 1
)
echo [QScope] Copying agent probe ...
xcopy "%ROOT%agent" "%OUTDIR%\agent\" /E /I /Y /Q >nul
if errorlevel 1 (
    echo [QScope] Failed to copy the agent folder. The published build is not usable.
    pause
    exit /b 1
)
rem Probe now ships inside the PyQt pack: keep only the MCP server in host agent\.
if exist "%OUTDIR%\agent\qscope_probe" rmdir /S /Q "%OUTDIR%\agent\qscope_probe"
if exist "%OUTDIR%\agent\sitecustomize.py" del /Q "%OUTDIR%\agent\sitecustomize.py"
rem Do not ship byte-code caches: stale .pyc from another Python version can
rem shadow sitecustomize.py on the target machine.
if exist "%OUTDIR%\agent\__pycache__" rmdir /S /Q "%OUTDIR%\agent\__pycache__"
if not exist "%OUTDIR%\agent\mcp_server.py" (
    echo [QScope] agent\mcp_server.py is missing in the output. Aborting.
    pause
    exit /b 1
)
if not exist "%OUTDIR%\plugins\qscope.arch.pyqt\agent\sitecustomize.py" (
    echo [QScope] PyQt pack is missing its Python probe ^(plugins\qscope.arch.pyqt\agent^). Aborting.
    pause
    exit /b 1
)
rem Design library is an optional resource folder (not an architecture pack).
if exist "%OUTDIR%\agent\design-md" (
    if not exist "%OUTDIR%\plugins\qscope.design-md\design-md" mkdir "%OUTDIR%\plugins\qscope.design-md\design-md"
    xcopy "%OUTDIR%\agent\design-md" "%OUTDIR%\plugins\qscope.design-md\design-md\" /E /I /Y /Q >nul
    rmdir /S /Q "%OUTDIR%\agent\design-md"
)
if not exist "%OUTDIR%\plugins\qscope.design-md\design-md\index.json" (
    echo [QScope] Design library is missing ^(plugins\qscope.design-md\design-md^). Aborting.
    pause
    exit /b 1
)
rem VERSION sits next to the exe: qscope_probe\__init__.py and mcp_server.py read it
rem so the probe / MCP server report the same number the csproj compiled in.
rem Without it they fall back to 0.0.0-dev and users cannot tell which build they run.
copy /Y "%ROOT%VERSION" "%OUTDIR%\VERSION" >nul
if errorlevel 1 (
    echo [QScope] Failed to copy VERSION into the output. Aborting.
    pause
    exit /b 1
)
echo.
echo [QScope] Distributable folder ready: "%OUTDIR%"
echo [QScope] Run "%OUTDIR%\QScope.exe". Requirements on the target machine:
echo           (nothing for .NET -- this build is self-contained)
echo           WebView2 Runtime         (only needed for web projects; Win10/11 usually has it)
echo           Python + PyQt6           (in the project you want to inspect, not in QScope)
pause
exit /b 0

:build_all
rem Why this exists: the test projects COMPILE-LINK the host sources (Compile Include
rem of ..\..\host\...). Adding a dependency to a shared source file (e.g. WebNode.cs
rem using ElementProfile) breaks those projects while the host still builds fine.
rem That happened in abfbef3 and silently killed `smoke` / `accept-web`.
call :find_dotnet
if not defined DOTNET (
    echo [QScope] .NET SDK was not found.
    echo [QScope] Install .NET 8 SDK: https://dotnet.microsoft.com/download/dotnet/8.0
    pause
    exit /b 1
)
echo [QScope] Building the whole solution...
"%DOTNET%" build "%ROOT%QScope.sln" -c Debug --nologo -v minimal
if errorlevel 1 (
    echo.
    echo [QScope] Solution build FAILED. Fix the errors above before committing.
    pause
    exit /b 1
)
echo [QScope] Solution build OK (0 errors).
pause
exit /b 0

:open_tests
start "" explorer.exe "%ROOT%tests"
exit /b 0

:help
echo.
echo QScope launcher
echo.
echo   start.bat              Launch the existing host build (no rebuild)
echo   start.bat build        Rebuild the host, then launch
echo   start.bat --no-build   Same as default (kept for old habits)
echo   start.bat test        Run all Python regression scripts
echo   start.bat e2e         Run the injection end-to-end test
echo   start.bat wtest       Run the multi-dialog probe regression
echo   start.bat smoke       Build and run the C# HostSmoke test
echo   start.bat smoke DIR   Run HostSmoke against a PyQt project DIR
echo   start.bat web-smoke   Build and run the web mode smoke test
echo   start.bat vp-smoke    Build and run the viewport scaling smoke test
echo   start.bat ui-smoke    Build and run the off-screen UI smoke test
echo   start.bat wpf-smoke   Build and run both WPF smokes (probe + host path)
echo   start.bat uia-smoke   Build and run the UIA channel smoke (WinUI 3 demo)
echo   start.bat accept-pyqt DIR  Full-chain acceptance on a real PyQt project
echo   start.bat accept-web  DIR  Full-chain acceptance on a real web project
echo   start.bat publish [DIR]   Build a distributable folder (host + agent probe)
echo   start.bat build-all   Build the whole solution (host + every test project)
echo   start.bat open-tests  Open the tests folder
echo.
pause
exit /b 0

:find_dotnet
set "DOTNET="
for /f "delims=" %%i in ('where dotnet 2^>nul') do if not defined DOTNET set "DOTNET=%%i"
if not defined DOTNET if exist "%ProgramFiles%\dotnet\dotnet.exe" set "DOTNET=%ProgramFiles%\dotnet\dotnet.exe"
if not defined DOTNET if exist "%ProgramFiles(x86)%\dotnet\dotnet.exe" set "DOTNET=%ProgramFiles(x86)%\dotnet\dotnet.exe"
if not defined DOTNET if exist "%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe" set "DOTNET=%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe"
exit /b 0
