@echo off
setlocal
cd /d "%~dp0"
echo Installing Glizz Chat dependencies...
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Install-Dependencies.ps1" -InstallAllUsers
if errorlevel 1 (
  echo.
  echo Dependency installation failed. Please run this file as Administrator.
  pause
  exit /b 1
)
echo.
echo Dependencies installed. Return to the Glizz Chat folder and start GlizzChat.exe.
pause
endlocal