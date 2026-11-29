@echo off
cd /d "%~dp0"
if exist "dist\StreemuPlay\StreemuPlay.Host.exe" (
  "dist\StreemuPlay\StreemuPlay.Host.exe" --lan
) else (
  dotnet run --project src\StreemuPlay.Host -- --lan
)
pause
