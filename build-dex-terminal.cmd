@echo off
rem Rebuild dist\DEX-Terminal.exe (payload.zip embedded) with Windows built-in csc.exe.
rem Usage: build-dex-terminal.cmd
setlocal
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0build-dex-terminal.ps1" %*
if errorlevel 1 exit /b 1
