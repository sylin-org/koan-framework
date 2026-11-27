@echo off
pushd "%~dp0"
dotnet run --project "PulseDesk.csproj" -- %*
set "koan_exit=%errorlevel%"
popd
exit /b %koan_exit%
