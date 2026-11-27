@echo off
pushd "%~dp0"
dotnet run --project "GardenCoop.C03.csproj" -- %*
set "koan_exit=%errorlevel%"
popd
exit /b %koan_exit%
