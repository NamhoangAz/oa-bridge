@echo off
rem Starts the OpenCode-free -> OpenAI-compatible bridge on http://127.0.0.1:24210/v1
cd /d "%~dp0"
node bridge.mjs
