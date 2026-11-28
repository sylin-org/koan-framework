@echo off
setlocal
pushd "%~dp0" >nul

echo [SnapVault] Starting MongoDB container (docker/compose.yml)...
docker compose -f "docker/compose.yml" up -d --wait mongo
if errorlevel 1 (
    set "koan_exit=%errorlevel%"
    popd
    exit /b %koan_exit%
)

set "Koan__Providers__Data=mongo"
set "Koan__Data__Mongo__ConnectionString=mongodb://localhost:5087"
set "Koan__Data__Mongo__Database=SnapVault"
set "Koan__Data__Sqlite__ConnectionString=Data Source=.koan/snapvault-vectors.db"

echo [SnapVault] Launching host studio backed by MongoDB (localhost:5087)...
dotnet run --project "SnapVault.csproj" -- %*
set "koan_exit=%errorlevel%"
popd
exit /b %koan_exit%
