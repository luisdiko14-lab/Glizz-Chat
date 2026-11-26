@echo off
setlocal
cd /d "%~dp0.."
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0build.ps1" %*
if errorlevel 1 (
  echo Glizz Chat build failed.
  pause
  exit /b 1
)
echo Glizz Chat build completed.
endlocal