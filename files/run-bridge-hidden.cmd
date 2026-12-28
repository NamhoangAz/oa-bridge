@echo off
rem Hidden launcher for the OA DeepSeek bridge (spawned on demand by oa-session.exe when
rem Antigravity opens; stopped when Antigravity closes). Logs append to bridge.log / bridge.err.log.
cd /d "%~dp0"
set "NODE=C:\Program Files\nodejs\node.exe"
if not exist "%NODE%" set "NODE=node"
"%NODE%" "%~dp0bridge.mjs" >> "%~dp0bridge.log" 2>> "%~dp0bridge.err.log"
