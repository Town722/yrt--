@echo off
chcp 65001 >nul
pushd "%~dp0Build"
if not exist "Patrol.exe" (
  echo [PatrolForestV2] Build\Patrol.exe not found. Run build.ps1 first.
  popd
  pause
  exit /b 1
)
start "" "Patrol.exe" %*
popd