@echo off
rem Hidden launcher for the OA DeepSeek bridge (spawned on demand by oa-session.exe when
rem the stack opens; stopped when the apps close). Logs append to bridge.log / bridge.err.log.
rem Node selection: OA_NODE_EXE (handed over by oa-session) -> node.exe >= 24 from the user
rem profile (%LOCALAPPDATA%\Programs\nodejs\<version>) -> node.exe >= 24 from Program Files
rem -> node.exe >= 24 anywhere on PATH. A stale Node (< 24) in "C:\Program Files\nodejs"
rem must never shadow the Node 24 that install.ps1 provisions for the user.
setlocal EnableExtensions
cd /d "%~dp0"
set "NODE="

if defined OA_NODE_EXE call :try "%OA_NODE_EXE%"
if not defined NODE (
  for /d %%D in ("%LOCALAPPDATA%\Programs\nodejs\*") do if not defined NODE call :try "%%~fD\node.exe"
)
if not defined NODE call :try "%LOCALAPPDATA%\Programs\nodejs\node.exe"
if not defined NODE call :try "%ProgramFiles%\nodejs\node.exe"
if not defined NODE call :try "%ProgramFiles(x86)%\nodejs\node.exe"
if not defined NODE (
  for /f "delims=" %%N in ('where node.exe 2^>nul') do if not defined NODE call :try "%%~fN"
)

if not defined NODE (
  >>"%~dp0bridge.err.log" echo [%DATE% %TIME%] bridge launcher: no node.exe ^>= 24 found in Program Files, %LOCALAPPDATA%\Programs\nodejs or PATH. Run DEX-Terminal.exe to install Node 24.
  exit /b 1
)

for %%D in ("%NODE%") do set "PATH=%%~dpD;%PATH%"
>>"%~dp0bridge.log" echo [%DATE% %TIME%] bridge launcher: node="%NODE%"
"%NODE%" "%~dp0bridge.mjs" >> "%~dp0bridge.log" 2>> "%~dp0bridge.err.log"
exit /b %ERRORLEVEL%

:try
if defined NODE exit /b 0
if "%~1"=="" exit /b 1
if not exist "%~1" exit /b 1
set "MAJ="
for /f "tokens=1 delims=v." %%V in ('"%~1" -v 2^>nul') do if not defined MAJ set "MAJ=%%V"
if not defined MAJ exit /b 1
if %MAJ% GEQ 24 (
  set "NODE=%~1"
  exit /b 0
)
exit /b 1
