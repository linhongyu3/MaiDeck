@echo off
cd /d "%~dp0"
echo [MaiDeck] Building slim folder app (framework-dependent; needs installed .NET 10 Desktop Runtime) ...
if exist "_build_publish" rmdir /S /Q "_build_publish"
dotnet publish "src\MaiDeck\MaiDeck.csproj" -c Release -r win-x64 -p:SelfContained=false -o "%~dp0_build_publish" --nologo
if errorlevel 1 goto fail
if exist "_build_old" rmdir /S /Q "_build_old"
if exist "app" move "app" "_build_old" >nul
if errorlevel 1 goto fail_close_app
mkdir "app"
xcopy /E /I /Y /Q "_build_publish\*" "app\" >nul
if errorlevel 1 goto fail_restore
if exist "_build_old\assets" move "_build_old\assets" "app\assets" >nul
if exist "_build_old\vendor" move "_build_old\vendor" "app\vendor" >nul
if exist "_build_old\data" move "_build_old\data" "app\data" >nul
copy /Y "README.md" "app\README.md" >nul
rmdir /S /Q "_build_publish"
rmdir /S /Q "_build_old"
echo [MaiDeck] Done: double-click app\MaiDeck.exe
pause
exit /b 0
:fail_close_app
echo [MaiDeck] Could not move app folder. Close MaiDeck.exe first, then retry.
pause
exit /b 1
:fail_restore
if exist "_build_old" (
  if exist "app" rmdir /S /Q "app"
  move "_build_old" "app" >nul
  echo [MaiDeck] Build failed; previous app folder restored.
  pause
  exit /b 1
)
:fail
echo [MaiDeck] Build failed.
pause
exit /b 1
