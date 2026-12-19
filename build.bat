@echo off
setlocal
cd /d "%~dp0"
echo [MaiDeck] Building slim folder app (framework-dependent; needs .NET 10 Desktop Runtime) ...

rem ---- preflight: build inputs present? ----
if not exist "assets\default_cover.png" (
  echo [MaiDeck] Missing assets\default_cover.png - run tools\extract-jackets.ps1 first (see README).
  goto fail
)
if not exist "vendor\MuConvert\MuConvert.exe" (
  echo [MaiDeck] Missing vendor\MuConvert\MuConvert.exe - run tools\fetch-muconvert.ps1 first (see README).
  goto fail
)

rem ---- publish WPF app ----
if exist "_build_publish" rmdir /S /Q "_build_publish"
dotnet publish "src\MaiDeck\MaiDeck.csproj" -c Release -r win-x64 -p:SelfContained=false -o "%~dp0_build_publish" --nologo
if errorlevel 1 goto fail_publish

rem ---- preserve user data across rebuild ----
if exist "_build_data_backup" rmdir /S /Q "_build_data_backup"
if exist "app\data" move "app\data" "_build_data_backup" >nul

rem ---- replace app folder ----
if exist "_build_old" rmdir /S /Q "_build_old"
if exist "app" move "app" "_build_old" >nul 2>&1
mkdir "app" >nul 2>&1
if exist "app\MaiDeck.exe" (
  echo [MaiDeck] Could not replace the app folder. Close MaiDeck.exe first, then retry.
  if not exist "app\data" if exist "_build_data_backup" move "_build_data_backup" "app\data" >nul
  goto fail
)
xcopy /E /I /Y /Q "_build_publish\*" "app\" >nul

rem ---- assemble assets + vendor from repo-root build inputs ----
xcopy /E /I /Y /Q "assets" "app\assets\" >nul
xcopy /E /I /Y /Q "vendor" "app\vendor\" >nul
copy /Y "README.md" "app\README.md" >nul

rem ---- restore user data ----
if exist "_build_data_backup" move "_build_data_backup" "app\data" >nul

rmdir /S /Q "_build_publish"
if exist "_build_old" rmdir /S /Q "_build_old"
echo [MaiDeck] Done: double-click app\MaiDeck.exe
pause
exit /b 0

:fail_publish
echo [MaiDeck] dotnet publish failed.
pause
exit /b 1

:fail
echo [MaiDeck] Build failed.
if not exist "app\data" if exist "_build_data_backup" move "_build_data_backup" "app\data" >nul
pause
exit /b 1
