@echo off
setlocal DisableDelayedExpansion
set "APP=%~dp0output\IPhoneControl-0.6.0-beta.1\IPhoneControl.exe"
if not exist "%APP%" set "APP=%~dp0output\IPhoneControl\IPhoneControl.exe"
if not exist "%APP%" (
  echo Build the app with scripts\Build.ps1 first, or extract the complete Windows download.
  pause
  exit /b 1
)
start "" "%APP%"
endlocal
