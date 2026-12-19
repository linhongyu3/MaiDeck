@echo off
cd /d "%~dp0"
if not exist "app\MaiDeck.exe" (
  echo [MaiDeck] app\MaiDeck.exe was not found. Run build.bat first.
  pause
  exit /b 1
)
start "" "%~dp0app\MaiDeck.exe"
