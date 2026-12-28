@echo off
rem Rebuild oa-session.exe from oa-session.cs with the .NET Framework 4.x compiler that ships with Windows.
rem Use this after editing oa-session.cs; install.ps1 already ships a prebuilt exe.
setlocal
cd /d "%~dp0"
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo csc.exe not found - .NET Framework 4.x is required.
  exit /b 1
)
"%CSC%" /nologo /target:winexe /optimize+ /codepage:65001 /out:"%~dp0oa-session.exe" /r:System.Management.dll "%~dp0oa-session.cs"
if errorlevel 1 exit /b 1
echo Built %~dp0oa-session.exe
